using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RestaurantFoodManagerSystem.Application.DTO.Ai;
using RestaurantFoodManagerSystem.Infrastructure.Ai;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;

namespace RestaurantFoodManagerSystem.Application.Services.Ai;

/// <summary>
/// Trợ lý BI Phân tích cho Admin: truy vấn chỉ đọc (<c>AsNoTracking()</c>) trên 5 lát cắt nghiệp vụ,
/// nạp số liệu thật cho Qwen phân tích đa lượt và có bộ tổng hợp C# dự phòng khi mất kết nối ngrok.
/// </summary>
public sealed class AiAdminAnalyticsService
{
    private readonly AppDbContext _db;
    private readonly AiIntentParser _intentParser;
    private readonly IQwenOpenAiClient _qwenClient;

    public AiAdminAnalyticsService(
        AppDbContext db,
        AiIntentParser intentParser,
        IQwenOpenAiClient qwenClient)
    {
        _db = db;
        _intentParser = intentParser;
        _qwenClient = qwenClient;
    }

    public async Task<AdminAnalyzeResponse> AnalyzeAsync(
        AdminAnalyzeRequest request,
        CancellationToken ct = default)
    {
        var prepared = await PrepareAnalysisContextAsync(request, ct);
        var messages = BuildAdminLlmMessages(prepared.Prompt, prepared.ContextText, request.History);
        var qwenResult = await _qwenClient.ChatAsync(messages, temperature: 0.2, maxTokens: 950, ct);

        var answer = qwenResult.Success
            ? qwenResult.Content
            : BuildDeterministicFallbackAnswer(prepared.Intent, prepared.FallbackInsights);

        return new AdminAnalyzeResponse
        {
            Answer = answer,
            AiMode = qwenResult.Success ? "qwen" : "fallback",
            Model = qwenResult.Model,
            LatencyMs = qwenResult.LatencyMs,
            FallbackReason = qwenResult.Success ? null : qwenResult.ErrorReason,
            ResolvedSlices = prepared.Intent.Slices,
            PeriodLabel = prepared.Intent.PeriodLabel,
            FromUtc = prepared.Intent.FromUtc,
            ToUtc = prepared.Intent.ToUtc,
            Metrics = prepared.DisplayMetrics,
            Tables = prepared.Tables,
            SuggestedFollowUps = prepared.FollowUps
        };
    }

    public async Task<AdminAnalyzeResponse> StreamAnalyzeAsync(
        AdminAnalyzeRequest request,
        Func<string, object, ValueTask> emitEvent,
        CancellationToken ct = default)
    {
        var prepared = await PrepareAnalysisContextAsync(request, ct);

        // Đẩy ngay thẻ KPI và bảng đối chiếu SQL (<50ms) để Admin thấy số liệu tức thì không chờ LLM
        await emitEvent("meta", new
        {
            resolvedSlices = prepared.Intent.Slices,
            periodLabel = prepared.Intent.PeriodLabel,
            fromUtc = prepared.Intent.FromUtc,
            toUtc = prepared.Intent.ToUtc,
            metrics = prepared.DisplayMetrics,
            tables = prepared.Tables,
            suggestedFollowUps = prepared.FollowUps
        });

        var messages = BuildAdminLlmMessages(prepared.Prompt, prepared.ContextText, request.History);
        var emittedAnyDelta = false;

        var qwenResult = await _qwenClient.StreamChatAsync(
            messages,
            onDelta: async chunk =>
            {
                emittedAnyDelta = true;
                await emitEvent("delta", new { text = chunk });
            },
            onStatus: async statusText =>
            {
                await emitEvent("status", new { message = statusText });
            },
            temperature: 0.2,
            maxTokens: 950,
            ct: ct);

        string finalAnswer;
        if (qwenResult.Success)
        {
            finalAnswer = qwenResult.Content;
        }
        else
        {
            finalAnswer = BuildDeterministicFallbackAnswer(prepared.Intent, prepared.FallbackInsights);
            if (!emittedAnyDelta)
            {
                await emitEvent("delta", new { text = finalAnswer });
            }
        }

        return new AdminAnalyzeResponse
        {
            Answer = finalAnswer, AiMode = qwenResult.Success ? "qwen" : "fallback",
            Model = qwenResult.Model, LatencyMs = qwenResult.LatencyMs,
            FallbackReason = qwenResult.Success ? null : qwenResult.ErrorReason,
            ResolvedSlices = prepared.Intent.Slices, PeriodLabel = prepared.Intent.PeriodLabel,
            FromUtc = prepared.Intent.FromUtc, ToUtc = prepared.Intent.ToUtc,
            Metrics = prepared.DisplayMetrics, Tables = prepared.Tables, SuggestedFollowUps = prepared.FollowUps
        };
    }

    private async Task<PreparedAdminAnalysis> PrepareAnalysisContextAsync(
        AdminAnalyzeRequest request,
        CancellationToken ct)
    {
        var prompt = (request.Prompt ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(prompt))
        {
            throw new ArgumentException("Vui lòng nhập câu hỏi hoặc chọn chủ đề phân tích.");
        }

        if (prompt.Length > 1500)
        {
            throw new ArgumentException("Câu hỏi phân tích không được vượt quá 1500 ký tự.");
        }

        var intent = await _intentParser.ResolveAdminIntentAsync(
            prompt,
            request.SliceHint,
            request.PeriodHint,
            ct);

        var metrics = new List<AiMetricCardDto>();
        var tables = new List<AiTableDto>();
        var contextBuilder = new StringBuilder();
        var fallbackInsights = new List<string>();

        contextBuilder.AppendLine($"Kỳ phân tích: {intent.PeriodLabel}");
        contextBuilder.AppendLine($"Mốc UTC: {intent.FromUtc:yyyy-MM-dd HH:mm} -> {intent.ToUtc:yyyy-MM-dd HH:mm}");

        foreach (var slice in intent.Slices)
        {
            switch (slice)
            {
                case AiAnalyticsSlices.Revenue:
                    await BuildRevenueSliceAsync(intent, metrics, tables, contextBuilder, fallbackInsights, ct);
                    break;
                case AiAnalyticsSlices.MenuEngineering:
                    await BuildMenuSliceAsync(intent, metrics, tables, contextBuilder, fallbackInsights, ct);
                    break;
                case AiAnalyticsSlices.Inventory:
                    await BuildInventorySliceAsync(intent, metrics, tables, contextBuilder, fallbackInsights, ct);
                    break;
                case AiAnalyticsSlices.Kitchen:
                    await BuildKitchenSliceAsync(intent, metrics, tables, contextBuilder, fallbackInsights, ct);
                    break;
                case AiAnalyticsSlices.TablesPromos:
                    await BuildTablesAndPromosSliceAsync(intent, metrics, tables, contextBuilder, fallbackInsights, ct);
                    break;
            }
        }

        return new PreparedAdminAnalysis(
            prompt,
            intent,
            metrics.Take(6).ToList(),
            tables,
            contextBuilder.ToString(),
            fallbackInsights,
            BuildFollowUpSuggestions(intent.Slices));
    }

    private sealed record PreparedAdminAnalysis(
        string Prompt,
        ResolvedAdminIntent Intent,
        List<AiMetricCardDto> DisplayMetrics,
        List<AiTableDto> Tables,
        string ContextText,
        List<string> FallbackInsights,
        List<string> FollowUps);

    private async Task BuildRevenueSliceAsync(
        ResolvedAdminIntent intent,
        List<AiMetricCardDto> metrics,
        List<AiTableDto> tables,
        StringBuilder ctx,
        List<string> insights,
        CancellationToken ct)
    {
        var currentPaid = await _db.Payments.AsNoTracking()
            .Where(p => p.Status == PaymentStatuses.Paid && p.PaidAt != null
                     && p.PaidAt >= intent.FromUtc && p.PaidAt < intent.ToUtc)
            .Select(p => new { PaidAt = p.PaidAt!.Value, p.Amount, p.OrderId, p.PaymentMethod })
            .ToListAsync(ct);

        var prevRevenue = await _db.Payments.AsNoTracking()
            .Where(p => p.Status == PaymentStatuses.Paid && p.PaidAt != null
                     && p.PaidAt >= intent.PrevFromUtc && p.PaidAt < intent.PrevToUtc)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;

        var totalRevenue = currentPaid.Sum(x => x.Amount);
        var paidOrders = currentPaid.Select(x => x.OrderId).Distinct().Count();
        var aov = paidOrders > 0 ? Math.Round(totalRevenue / paidOrders, 0, MidpointRounding.AwayFromZero) : 0m;

        decimal? deltaPct = prevRevenue > 0
            ? Math.Round((totalRevenue - prevRevenue) / prevRevenue * 100m, 1, MidpointRounding.AwayFromZero)
            : null;

        var deltaText = deltaPct.HasValue
            ? $"{(deltaPct.Value >= 0 ? "+" : "")}{deltaPct.Value:0.#}% so với kỳ trước ({FormatVnd(prevRevenue)})"
            : (totalRevenue > 0 ? "Kỳ trước chưa phát sinh doanh thu" : "Chưa có giao dịch thanh toán");

        metrics.Add(new AiMetricCardDto
        {
            Label = "Doanh thu thực thu",
            Value = FormatVnd(totalRevenue),
            Subtext = deltaText,
            Tone = deltaPct is < -5m ? "warning" : (totalRevenue > 0 ? "positive" : "neutral")
        });

        metrics.Add(new AiMetricCardDto
        {
            Label = "Đơn đã thu & Giá trị TB",
            Value = $"{paidOrders} đơn",
            Subtext = $"Trung bình {FormatVnd(aov)} / đơn",
            Tone = "neutral"
        });

        // Khung giờ (giờ VN) để tìm giờ cao điểm / thấp điểm
        var byHour = currentPaid
            .GroupBy(x => (x.PaidAt + VietnamTime.Offset).Hour)
            .Select(g => new
            {
                Hour = g.Key,
                Revenue = g.Sum(x => x.Amount),
                Orders = g.Select(x => x.OrderId).Distinct().Count()
            })
            .OrderByDescending(x => x.Revenue)
            .ToList();

        var byMethod = currentPaid
            .GroupBy(x => string.IsNullOrWhiteSpace(x.PaymentMethod) ? "Khác" : x.PaymentMethod)
            .Select(g => new
            {
                Method = g.Key,
                Revenue = g.Sum(x => x.Amount),
                Count = g.Count(),
                Share = totalRevenue > 0 ? Math.Round(g.Sum(x => x.Amount) / totalRevenue * 100m, 1) : 0m
            })
            .OrderByDescending(x => x.Revenue)
            .ToList();

        var shiftVariances = await _db.CashierShifts.AsNoTracking()
            .Where(s => s.OpenedAt >= intent.FromUtc && s.OpenedAt < intent.ToUtc
                     && s.Status == CashierShiftStatuses.Closed && s.Variance != null && s.Variance != 0)
            .Select(s => new { s.ShiftId, Variance = s.Variance!.Value })
            .ToListAsync(ct);

        if (byMethod.Count > 0)
        {
            tables.Add(new AiTableDto
            {
                Title = $"Cơ cấu doanh thu theo phương thức ({intent.PeriodLabel})",
                Columns = ["Phương thức", "Số giao dịch", "Doanh thu", "Tỷ trọng"],
                Rows = byMethod.Select(m => (IReadOnlyList<string>)
                [
                    m.Method,
                    m.Count.ToString(CultureInfo.InvariantCulture),
                    FormatVnd(m.Revenue),
                    $"{m.Share:0.#}%"
                ]).ToList()
            });
        }

        ctx.AppendLine("\n[MẢNG 1: DOANH THU & XU HƯỚNG]");
        ctx.AppendLine($"- Tổng thu đã thanh toán: {FormatVnd(totalRevenue)} ({paidOrders} đơn, TB {FormatVnd(aov)}/đơn). So kỳ trước: {deltaText}.");
        if (byHour.Count > 0)
        {
            var peak = byHour[0];
            var quiet = byHour[^1];
            ctx.AppendLine($"- Khung giờ cao điểm: {peak.Hour:00}:00–{peak.Hour:00}:59 ({FormatVnd(peak.Revenue)}, {peak.Orders} đơn); khung giờ thấp nhất có khách: {quiet.Hour:00}:00 ({FormatVnd(quiet.Revenue)}).");
            insights.Add($"**Doanh thu ({intent.PeriodLabel}):** Đạt **{FormatVnd(totalRevenue)}** trên **{paidOrders} đơn** (trung bình **{FormatVnd(aov)}/đơn**, {deltaText}). Khung giờ cao điểm nhất là **{peak.Hour:00}:00–{peak.Hour:00}:59** ({FormatVnd(peak.Revenue)}).");
        }
        else
        {
            insights.Add($"**Doanh thu ({intent.PeriodLabel}):** Chưa ghi nhận giao dịch thanh toán thành công trong khoảng thời gian này (kỳ trước: **{FormatVnd(prevRevenue)}**).");
        }

        if (byMethod.Count > 0)
        {
            ctx.AppendLine("- Phương thức thanh toán: " + string.Join("; ", byMethod.Select(m => $"{m.Method}: {FormatVnd(m.Revenue)} ({m.Share:0.#}%)")));
        }

        if (shiftVariances.Count > 0)
        {
            var netVar = shiftVariances.Sum(s => s.Variance);
            ctx.AppendLine($"- Cảnh báo đối soát két thu ngân: {shiftVariances.Count} ca đóng có chênh lệch tiền mặt, tổng lệch {FormatVnd(netVar)}.");
            insights.Add($"**Đối soát thu ngân:** Có **{shiftVariances.Count} ca** lệch tiền mặt (tổng chênh lệch **{FormatVnd(netVar)}**), cần kiểm tra sổ ca.");
        }
    }

    private async Task BuildMenuSliceAsync(
        ResolvedAdminIntent intent,
        List<AiMetricCardDto> metrics,
        List<AiTableDto> tables,
        StringBuilder ctx,
        List<string> insights,
        CancellationToken ct)
    {
        var paidOrderIds = _db.Payments.AsNoTracking()
            .Where(x => x.Status == PaymentStatuses.Paid && x.PaidAt != null
                     && x.PaidAt >= intent.FromUtc && x.PaidAt < intent.ToUtc)
            .Select(x => x.OrderId)
            .Distinct();

        var soldRows = await (
            from oi in _db.OrderItems.AsNoTracking()
            join fs in _db.FoodSizes.AsNoTracking() on oi.SizeId equals fs.SizeId
            join f in _db.Foods.AsNoTracking() on fs.FoodId equals f.FoodId
            where paidOrderIds.Contains(oi.OrderId) && oi.Status != OrderStatuses.Cancelled
            group oi by new { f.FoodId, f.FoodName, fs.SizeId, fs.SizeName } into g
            select new
            {
                g.Key.FoodId,
                g.Key.FoodName,
                g.Key.SizeId,
                g.Key.SizeName,
                QuantitySold = g.Sum(x => x.Quanlity),
                Revenue = g.Sum(x => x.Quanlity * x.UnitPrice)
            }).ToListAsync(ct);

        var activeFoodCount = await _db.Foods.AsNoTracking().CountAsync(f => f.IsActive, ct);
        var soldFoodIds = soldRows.Select(x => x.FoodId).Distinct().ToHashSet();
        var zeroSaleFoods = await _db.Foods.AsNoTracking()
            .Where(f => f.IsActive && !soldFoodIds.Contains(f.FoodId))
            .Select(f => f.FoodName)
            .Take(8)
            .ToListAsync(ct);

        var sizeIds = soldRows.Select(x => x.SizeId).Distinct().ToList();
        var activeRecipes = sizeIds.Count == 0
            ? []
            : await _db.Recipes.AsNoTracking()
                .Where(r => r.IsActive && sizeIds.Contains(r.SizeId))
                .Select(r => new { r.RecipeId, r.SizeId })
                .ToListAsync(ct);

        var recipeBySize = activeRecipes
            .GroupBy(r => r.SizeId)
            .ToDictionary(g => g.Key, g => g.First().RecipeId);

        var recipeIds = recipeBySize.Values.Distinct().ToList();
        var recipeIngredients = recipeIds.Count == 0
            ? []
            : await _db.RecipeIngredients.AsNoTracking()
                .Where(ri => recipeIds.Contains(ri.RecipeId))
                .Select(ri => new { ri.RecipeId, ri.IngredientId, ri.Quanlity })
                .ToListAsync(ct);

        var ingredientIds = recipeIngredients.Select(ri => ri.IngredientId).Distinct().ToList();
        var costRows = ingredientIds.Count == 0
            ? []
            : await (
                from poi in _db.PurchaseOrderItems.AsNoTracking()
                join po in _db.PurchaseOrders.AsNoTracking() on poi.PurchaseOrderId equals po.Id
                where po.ReceivedAt != null && ingredientIds.Contains(poi.IngredientId)
                group poi by poi.IngredientId into g
                select new
                {
                    IngredientId = g.Key,
                    TotalQty = g.Sum(x => x.Quanlity),
                    TotalCost = g.Sum(x => x.TotalPrice)
                }).ToListAsync(ct);

        var avgCostByIngredient = costRows
            .Where(x => x.TotalQty > 0)
            .ToDictionary(x => x.IngredientId, x => x.TotalCost / x.TotalQty);

        var ingredientsByRecipe = recipeIngredients
            .GroupBy(ri => ri.RecipeId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var medianQty = soldRows.Count > 0
            ? soldRows.Select(x => x.QuantitySold).OrderBy(x => x).ElementAt(soldRows.Count / 2)
            : 0;

        var evaluated = soldRows.Select(row =>
        {
            var missingRecipe = !recipeBySize.TryGetValue(row.SizeId, out var recipeId);
            var missingCost = false;
            var unitCogs = 0m;

            if (!missingRecipe && ingredientsByRecipe.TryGetValue(recipeId, out var lines))
            {
                foreach (var line in lines)
                {
                    if (avgCostByIngredient.TryGetValue(line.IngredientId, out var avg))
                    {
                        unitCogs += line.Quanlity * avg;
                    }
                    else
                    {
                        missingCost = true;
                    }
                }
            }

            var cogs = Math.Round(unitCogs * row.QuantitySold, 0, MidpointRounding.AwayFromZero);
            var grossProfit = row.Revenue - cogs;
            var marginPct = row.Revenue > 0 ? Math.Round(grossProfit / row.Revenue * 100m, 1) : 0m;
            return new
            {
                Label = $"{row.FoodName} ({row.SizeName})",
                row.QuantitySold,
                row.Revenue,
                Cogs = cogs,
                GrossProfit = grossProfit,
                MarginPct = marginPct,
                MissingData = missingRecipe || missingCost
            };
        }).OrderByDescending(x => x.QuantitySold).ThenByDescending(x => x.GrossProfit).ToList();

        var totalItemRev = evaluated.Sum(x => x.Revenue);
        var totalCogs = evaluated.Sum(x => x.Cogs);
        var totalGross = totalItemRev - totalCogs;
        var avgMargin = totalItemRev > 0 ? Math.Round(totalGross / totalItemRev * 100m, 1) : 0m;

        metrics.Add(new AiMetricCardDto
        {
            Label = "Lãi gộp món ăn (ước tính)",
            Value = FormatVnd(totalGross),
            Subtext = $"Biên lãi gộp {avgMargin:0.#}% · Giá vốn {FormatVnd(totalCogs)}",
            Tone = avgMargin >= 50m ? "positive" : "neutral"
        });

        if (evaluated.Count > 0)
        {
            var topRows = evaluated.Take(intent.TopLimit).Select(x =>
            {
                var groupTag = x.MissingData
                    ? "Thiếu định lượng/giá nhập"
                    : (x.QuantitySold >= medianQty && x.MarginPct >= avgMargin)
                        ? "Ngôi sao (Bán chạy · Lãi cao)"
                        : (x.QuantitySold >= medianQty)
                            ? "Bò sữa (Bán chạy · Lãi mỏng)"
                            : (x.MarginPct >= avgMargin)
                                ? "Tiềm năng (Lãi cao · Ít khách)"
                                : "Cần tối ưu";

                return (IReadOnlyList<string>)
                [
                    x.Label,
                    x.QuantitySold.ToString(CultureInfo.InvariantCulture),
                    FormatVnd(x.Revenue),
                    FormatVnd(x.GrossProfit),
                    $"{x.MarginPct:0.#}%",
                    groupTag
                ];
            }).ToList();

            tables.Add(new AiTableDto
            {
                Title = $"Phân tích thực đơn & Biên lợi nhuận (Top {topRows.Count})",
                Columns = ["Món (Size)", "SL bán", "Doanh thu món", "Lãi gộp", "Biên lãi", "Phân nhóm"],
                Rows = topRows
            });
        }

        ctx.AppendLine("\n[MẢNG 2: THỰC ĐƠN, MÓN BÁN CHẠY & BIÊN LỢI NHUẬN]");
        ctx.AppendLine($"- Số món đang mở bán: {activeFoodCount} món ({soldFoodIds.Count} món phát sinh doanh số, {activeFoodCount - soldFoodIds.Count} món chưa bán được).");
        ctx.AppendLine($"- Tổng doanh thu cấp món: {FormatVnd(totalItemRev)}, COGS: {FormatVnd(totalCogs)}, Lãi gộp: {FormatVnd(totalGross)} (biên TB {avgMargin:0.#}%).");

        if (evaluated.Count > 0)
        {
            foreach (var d in evaluated.Take(intent.TopLimit))
            {
                ctx.AppendLine($"  + {d.Label}: bán {d.QuantitySold}, thu {FormatVnd(d.Revenue)}, lãi gộp {FormatVnd(d.GrossProfit)} ({d.MarginPct:0.#}%){(d.MissingData ? " [Thiếu công thức/giá nhập]" : "")}");
            }

            var bestSeller = evaluated[0];
            var highestProfit = evaluated.OrderByDescending(x => x.GrossProfit).First();
            insights.Add($"**Thực đơn & Lợi nhuận:** Món bán chạy nhất là **{bestSeller.Label}** (**{bestSeller.QuantitySold} phần**, thu {FormatVnd(bestSeller.Revenue)}); món mang lại lãi gộp cao nhất là **{highestProfit.Label}** (**{FormatVnd(highestProfit.GrossProfit)}**, biên {highestProfit.MarginPct:0.#}%).");
        }
        else
        {
            insights.Add("**Thực đơn & Lợi nhuận:** Chưa có món đã thanh toán trong kỳ để xếp hạng biên lợi nhuận.");
        }

        if (zeroSaleFoods.Count > 0)
        {
            ctx.AppendLine($"- Món đang bán nhưng 0 lượt gọi trong kỳ (mẫu): {string.Join(", ", zeroSaleFoods)}.");
            insights.Add($"**Món chậm luân chuyển:** Có **{activeFoodCount - soldFoodIds.Count} món** chưa phát sinh đơn trong kỳ (tiêu biểu: {string.Join(", ", zeroSaleFoods.Take(4))}) — nên ghép combo hoặc gợi ý tại bàn.");
        }
    }

    private async Task BuildInventorySliceAsync(
        ResolvedAdminIntent intent,
        List<AiMetricCardDto> metrics,
        List<AiTableDto> tables,
        StringBuilder ctx,
        List<string> insights,
        CancellationToken ct)
    {
        var nowUtc = DateTime.UtcNow;
        var burnWindowDays = 14m;
        var burnFromUtc = nowUtc.AddDays(-14);

        var stockRows = await (
            from ing in _db.Ingredients.AsNoTracking()
            join inv in _db.Inventories.AsNoTracking() on ing.IngredientId equals inv.IngredientId into invGroup
            from inv in invGroup.DefaultIfEmpty()
            where ing.IsActive
            select new
            {
                ing.IngredientId,
                ing.Name,
                ing.Unit,
                ing.MinimumStock,
                ing.StockStatus,
                CurrentQty = inv != null ? inv.Quanlity : 0m
            }).ToListAsync(ct);

        var burnRows = await _db.InventoryTransactions.AsNoTracking()
            .Where(t => t.CreatedAt >= burnFromUtc && t.QuanlityAfter < t.QuanlityBefore)
            .GroupBy(t => t.IngredientId)
            .Select(g => new
            {
                IngredientId = g.Key,
                TotalConsumed = g.Sum(x => x.QuanlityBefore - x.QuanlityAfter)
            })
            .ToListAsync(ct);

        var burnByIng = burnRows.ToDictionary(x => x.IngredientId, x => x.TotalConsumed / burnWindowDays);

        var analyzed = stockRows.Select(s =>
        {
            var dailyBurn = burnByIng.GetValueOrDefault(s.IngredientId, 0m);
            decimal? daysLeft = dailyBurn > 0.001m
                ? Math.Round(Math.Max(0m, s.CurrentQty) / dailyBurn, 1)
                : null;
            var isAlert = s.CurrentQty <= s.MinimumStock
                       || s.StockStatus != IngredientStockStatuses.Available
                       || (daysLeft.HasValue && daysLeft.Value < 3.0m);
            return new
            {
                s.IngredientId,
                s.Name,
                s.Unit,
                s.CurrentQty,
                s.MinimumStock,
                s.StockStatus,
                DailyBurn = Math.Round(dailyBurn, 2),
                DaysLeft = daysLeft,
                IsAlert = isAlert
            };
        })
        .OrderByDescending(x => x.IsAlert)
        .ThenBy(x => x.DaysLeft ?? 9999m)
        .ThenBy(x => x.CurrentQty - x.MinimumStock)
        .ToList();

        var alertCount = analyzed.Count(x => x.IsAlert);
        metrics.Add(new AiMetricCardDto
        {
            Label = "Cảnh báo nguyên liệu kho",
            Value = $"{alertCount} / {analyzed.Count}",
            Subtext = alertCount > 0 ? "Dưới định mức, báo hỏng hoặc < 3 ngày tồn" : "Tất cả nguyên liệu đều an toàn",
            Tone = alertCount > 0 ? "danger" : "positive"
        });

        var tableItems = analyzed.Take(Math.Max(intent.TopLimit, 8)).ToList();
        if (tableItems.Count > 0)
        {
            tables.Add(new AiTableDto
            {
                Title = "Tồn kho & Dự báo ngày cạn nguyên liệu (theo tốc độ tiêu hao 14 ngày)",
                Columns = ["Nguyên liệu", "Tồn hiện tại", "Tối thiểu", "Tiêu hao/ngày", "Dự kiến còn", "Trạng thái"],
                Rows = tableItems.Select(x => (IReadOnlyList<string>)
                [
                    x.Name,
                    $"{x.CurrentQty:0.##} {x.Unit}",
                    $"{x.MinimumStock:0.##} {x.Unit}",
                    x.DailyBurn > 0 ? $"{x.DailyBurn:0.##} {x.Unit}" : "0",
                    x.DaysLeft.HasValue ? $"~{x.DaysLeft.Value:0.#} ngày" : "Chưa tiêu hao",
                    TranslateStockStatus(x.StockStatus, x.CurrentQty, x.MinimumStock)
                ]).ToList()
            });
        }

        ctx.AppendLine("\n[MẢNG 3: TỒN KHO & DỰ BÁO CẠN HÀNG]");
        ctx.AppendLine($"- Tổng nguyên liệu hoạt động: {analyzed.Count}; cần nhập gấp/xử lý: {alertCount}.");
        foreach (var item in analyzed.Where(x => x.IsAlert).Take(8))
        {
            ctx.AppendLine($"  + {item.Name}: tồn {item.CurrentQty:0.##} {item.Unit} (min {item.MinimumStock:0.##}), tiêu hao {item.DailyBurn:0.##}/ngày, còn {(item.DaysLeft.HasValue ? $"{item.DaysLeft.Value:0.#} ngày" : "N/A")}, trạng thái {item.StockStatus}.");
        }

        if (alertCount > 0)
        {
            var topUrgent = string.Join(", ", analyzed.Where(x => x.IsAlert).Take(4).Select(x => x.Name));
            insights.Add($"**Tồn kho & Dự báo nhập hàng:** Có **{alertCount} nguyên liệu** chạm ngưỡng rủi ro (cần ưu tiên nhập: **{topUrgent}**).");
        }
        else
        {
            insights.Add($"**Tồn kho:** Toàn bộ **{analyzed.Count} nguyên liệu** đang trên mức tối thiểu và đủ đáp ứng trên 3 ngày vận hành.");
        }
    }

    private async Task BuildKitchenSliceAsync(
        ResolvedAdminIntent intent,
        List<AiMetricCardDto> metrics,
        List<AiTableDto> tables,
        StringBuilder ctx,
        List<string> insights,
        CancellationToken ct)
    {
        var kitchenTickets = await _db.KitchenOrders.AsNoTracking()
            .Where(k => k.SentAt >= intent.FromUtc && k.SentAt < intent.ToUtc)
            .Select(k => new { k.KitchenOrderId, k.Status, k.SentAt, k.StartedAt, k.CompletedAt })
            .ToListAsync(ct);

        var completedDurations = kitchenTickets
            .Where(k => k.CompletedAt.HasValue && k.CompletedAt.Value >= k.SentAt)
            .Select(k => (k.CompletedAt!.Value - k.SentAt).TotalMinutes)
            .ToList();

        var avgPrepMin = completedDurations.Count > 0 ? Math.Round(completedDurations.Average(), 1) : 0.0;
        var slowTickets = completedDurations.Count(m => m > 20.0);
        var openBacklog = await _db.KitchenOrders.AsNoTracking()
            .CountAsync(k => k.Status != KitchenStatuses.Completed && k.Status != KitchenStatuses.Cancelled, ct);

        var cancelledItems = await (
            from oi in _db.OrderItems.AsNoTracking()
            join fs in _db.FoodSizes.AsNoTracking() on oi.SizeId equals fs.SizeId
            join f in _db.Foods.AsNoTracking() on fs.FoodId equals f.FoodId
            where oi.Status == OrderStatuses.Cancelled
               && ((oi.CancelledAt != null && oi.CancelledAt >= intent.FromUtc && oi.CancelledAt < intent.ToUtc)
                   || (oi.CancelledAt == null && oi.CreatedAt >= intent.FromUtc && oi.CreatedAt < intent.ToUtc))
            select new
            {
                f.FoodName,
                oi.Quanlity,
                Value = oi.Quanlity * oi.UnitPrice,
                Reason = string.IsNullOrWhiteSpace(oi.CancelReason) ? "Không ghi rõ lý do" : oi.CancelReason.Trim()
            }).ToListAsync(ct);

        var cancelledOrdersCount = await _db.Orders.AsNoTracking()
            .CountAsync(o => o.Status == OrderStatuses.Cancelled && o.CreatedAt >= intent.FromUtc && o.CreatedAt < intent.ToUtc, ct);

        var cancelledQty = cancelledItems.Sum(x => x.Quanlity);
        var cancelledValue = cancelledItems.Sum(x => x.Value);

        metrics.Add(new AiMetricCardDto
        {
            Label = "Tốc độ bếp TB & Phiếu trễ",
            Value = completedDurations.Count > 0 ? $"{avgPrepMin:0.#} phút" : "Chưa có phiếu xong",
            Subtext = $"Trễ >20p: {slowTickets} phiếu · Đang mở: {openBacklog} phiếu",
            Tone = slowTickets > 0 || avgPrepMin > 18 ? "warning" : "positive"
        });

        var cancelByReason = cancelledItems
            .GroupBy(x => x.Reason)
            .Select(g => new
            {
                Reason = g.Key,
                Qty = g.Sum(x => x.Quanlity),
                Value = g.Sum(x => x.Value),
                TopFoods = string.Join(", ", g.GroupBy(i => i.FoodName).OrderByDescending(fg => fg.Sum(z => z.Quanlity)).Take(2).Select(fg => fg.Key))
            })
            .OrderByDescending(x => x.Qty)
            .Take(6)
            .ToList();

        if (cancelByReason.Count > 0)
        {
            tables.Add(new AiTableDto
            {
                Title = $"Phân tích lý do huỷ món ({intent.PeriodLabel})",
                Columns = ["Lý do huỷ", "SL món huỷ", "Giá trị huỷ", "Món bị ảnh hưởng"],
                Rows = cancelByReason.Select(r => (IReadOnlyList<string>)
                [
                    r.Reason,
                    r.Qty.ToString(CultureInfo.InvariantCulture),
                    FormatVnd(r.Value),
                    r.TopFoods
                ]).ToList()
            });
        }

        ctx.AppendLine("\n[MẢNG 4: HIỆU SUẤT BẾP & TỶ LỆ HUỶ MÓN]");
        ctx.AppendLine($"- Tổng phiếu bếp trong kỳ: {kitchenTickets.Count} (hoàn tất {completedDurations.Count}, đang chờ xử lý hiện tại {openBacklog}).");
        ctx.AppendLine($"- Thời gian ra món trung bình: {avgPrepMin:0.#} phút; số phiếu quá 20 phút: {slowTickets}.");
        ctx.AppendLine($"- Huỷ đơn/món: {cancelledOrdersCount} đơn huỷ trọn vẹn; {cancelledQty} phần món bị huỷ (tương đương {FormatVnd(cancelledValue)}).");
        foreach (var r in cancelByReason)
        {
            ctx.AppendLine($"  + Lý do \"{r.Reason}\": {r.Qty} phần ({FormatVnd(r.Value)}) — món: {r.TopFoods}");
        }

        insights.Add($"**Bếp & Huỷ món:** Thời gian hoàn tất phiếu bếp trung bình **{avgPrepMin:0.#} phút** ({slowTickets} phiếu quá 20 phút). Ghi nhận **{cancelledQty} phần món huỷ** ({FormatVnd(cancelledValue)}) và **{cancelledOrdersCount} đơn huỷ**.");
    }

    private async Task BuildTablesAndPromosSliceAsync(
        ResolvedAdminIntent intent,
        List<AiMetricCardDto> metrics,
        List<AiTableDto> tables,
        StringBuilder ctx,
        List<string> insights,
        CancellationToken ct)
    {
        var areaPerfRows = await (
            from o in _db.Orders.AsNoTracking()
            join t in _db.RestaurantTables.AsNoTracking() on o.TableId equals t.TableId
            join a in _db.TableAreas.AsNoTracking() on t.AreaId equals a.AreaId into areas
            from a in areas.DefaultIfEmpty()
            where o.Status == OrderStatuses.Paid && o.CreatedAt >= intent.FromUtc && o.CreatedAt < intent.ToUtc
            group o by (a != null ? a.AreaName : "Chưa phân khu") into g
            select new
            {
                AreaName = g.Key,
                OrderCount = g.Count(),
                Revenue = g.Sum(x => x.TotalAmount)
            })
            .ToListAsync(ct);

        var areaPerf = areaPerfRows
            .OrderByDescending(x => x.Revenue)
            .ToList();

        var reservations = await _db.TableReservations.AsNoTracking()
            .Where(r => r.ReservedFrom >= intent.FromUtc && r.ReservedFrom < intent.ToUtc)
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count(), Guests = g.Sum(x => x.PartySize) })
            .ToListAsync(ct);

        var totalRes = reservations.Sum(x => x.Count);
        var noShowOrCancel = reservations
            .Where(x => x.Status == TableReservationStatuses.NoShow || x.Status == TableReservationStatuses.Cancelled)
            .Sum(x => x.Count);
        var noShowRate = totalRes > 0 ? Math.Round((decimal)noShowOrCancel / totalRes * 100m, 1) : 0m;

        var promoPerf = await (
            from o in _db.Orders.AsNoTracking()
            join pr in _db.Promotions.AsNoTracking() on o.PromotionId equals pr.Id
            where o.PromotionId != null && o.Status != OrderStatuses.Cancelled
               && o.CreatedAt >= intent.FromUtc && o.CreatedAt < intent.ToUtc
            group o by new { pr.Id, pr.Name } into g
            select new
            {
                g.Key.Name,
                UsedOrders = g.Count(),
                TotalDiscount = g.Sum(x => x.DiscountAmount),
                NetRevenue = g.Sum(x => x.TotalAmount)
            })
            .OrderByDescending(x => x.UsedOrders)
            .ToListAsync(ct);

        metrics.Add(new AiMetricCardDto
        {
            Label = "Lịch đặt bàn & Tỷ lệ huỷ/vắng",
            Value = $"{totalRes} lịch",
            Subtext = totalRes > 0 ? $"Huỷ/No-show: {noShowOrCancel} ({noShowRate:0.#}%)" : "Chưa có lịch đặt bàn trong kỳ",
            Tone = noShowRate > 25m ? "warning" : "neutral"
        });

        if (areaPerf.Count > 0)
        {
            tables.Add(new AiTableDto
            {
                Title = $"Hiệu suất theo khu vực bàn ({intent.PeriodLabel})",
                Columns = ["Khu vực", "Số đơn thanh toán", "Tổng giá trị đơn"],
                Rows = areaPerf.Select(a => (IReadOnlyList<string>)
                [
                    a.AreaName,
                    a.OrderCount.ToString(CultureInfo.InvariantCulture),
                    FormatVnd(a.Revenue)
                ]).ToList()
            });
        }

        if (promoPerf.Count > 0)
        {
            tables.Add(new AiTableDto
            {
                Title = $"Hiệu quả chương trình khuyến mãi ({intent.PeriodLabel})",
                Columns = ["Khuyến mãi", "Lượt áp dụng", "Tổng giảm giá", "Doanh thu ròng mang về"],
                Rows = promoPerf.Select(p => (IReadOnlyList<string>)
                [
                    p.Name,
                    p.UsedOrders.ToString(CultureInfo.InvariantCulture),
                    FormatVnd(p.TotalDiscount),
                    FormatVnd(p.NetRevenue)
                ]).ToList()
            });
        }

        ctx.AppendLine("\n[MẢNG 5: KHU VỰC BÀN, ĐẶT BÀN & KHUYẾN MÃI]");
        if (areaPerf.Count > 0)
        {
            ctx.AppendLine("- Doanh thu theo khu vực: " + string.Join("; ", areaPerf.Select(a => $"{a.AreaName}: {FormatVnd(a.Revenue)} ({a.OrderCount} đơn)")));
        }

        ctx.AppendLine($"- Đặt bàn trước: tổng {totalRes} lịch; chi tiết: " +
                       (reservations.Count > 0
                           ? string.Join(", ", reservations.Select(r => $"{r.Status}={r.Count} ({r.Guests} khách)"))
                           : "không có"));

        if (promoPerf.Count > 0)
        {
            ctx.AppendLine("- Khuyến mãi đã dùng: " + string.Join("; ", promoPerf.Select(p => $"{p.Name}: {p.UsedOrders} đơn, giảm {FormatVnd(p.TotalDiscount)}, thu ròng {FormatVnd(p.NetRevenue)}")));
        }

        insights.Add($"**Bàn, Đặt chỗ & Khuyến mãi:** Có **{totalRes} lịch đặt bàn** (huỷ/no-show **{noShowRate:0.#}%**) và **{promoPerf.Sum(x => x.UsedOrders)} đơn** áp dụng khuyến mãi (tổng giảm **{FormatVnd(promoPerf.Sum(x => x.TotalDiscount))}**).");
    }

    private static List<QwenChatMessage> BuildAdminLlmMessages(
        string userPrompt,
        string groundedDataContext,
        List<ConversationTurnDto>? history)
    {
        var messages = new List<QwenChatMessage>
        {
            new(
                "system",
                """
                Bạn là Chuyên gia Phân tích Vận hành & Tài chính Nhà hàng Sahara (trợ lý BI dành riêng cho Admin).
                QUY TẮC BẮT BUỘC:
                1. CHỈ sử dụng con số có thật trong phần [DỮ LIỆU HỆ THỐNG ĐÃ KIỂM CHỨNG] dưới đây. TUYỆT ĐỐI KHÔNG tự bịa doanh thu, tên món, tồn kho hay phần trăm. Nếu kỳ đang xem bằng 0 đồng hoặc chưa có đơn, hãy nói thẳng là chưa phát sinh giao dịch.
                2. Trả lời bằng tiếng Việt súc tích, rõ ràng, chia 3 phần ngắn gọn:
                   - **Điểm chính:** Nêu 2–4 con số quan trọng nhất trả lời trực tiếp câu hỏi.
                   - **Nhận định nguyên nhân / Điểm nghẽn:** Chỉ ra món lãi mỏng, nguyên liệu sắp cạn, giờ vắng khách hoặc lý do huỷ món (nếu dữ liệu có).
                   - **Đề xuất hành động ngay:** 2–3 việc cụ thể chủ quán có thể làm ngay (nhập kho, đẩy combo giờ thấp điểm, kiểm tra định lượng món...).
                3. Định dạng tiền tệ VNĐ dễ đọc (ví dụ: 1.250.000 đ).
                """)
        };

        if (history is { Count: > 0 })
        {
            foreach (var turn in history)
            {
                var role = string.Equals(turn.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                    ? "assistant"
                    : "user";
                var text = (turn.Content ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    messages.Add(new QwenChatMessage(role, text));
                }
            }
        }

        messages.Add(new QwenChatMessage(
            "user",
            $"[DỮ LIỆU HỆ THỐNG ĐÃ KIỂM CHỨNG]\n{groundedDataContext}\n\n[CÂU HỎI CỦA ADMIN]\n{userPrompt}"));

        return messages;
    }

    private static string BuildDeterministicFallbackAnswer(
        ResolvedAdminIntent intent,
        IReadOnlyList<string> insights)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"### Báo cáo tổng hợp nhanh — {intent.PeriodLabel}");
        sb.AppendLine("*(Chế độ phân tích định lượng nội bộ — hiển thị trực tiếp từ cơ sở dữ liệu nhà hàng)*");
        sb.AppendLine();

        foreach (var line in insights)
        {
            sb.AppendLine($"- {line}");
        }

        sb.AppendLine();
        sb.AppendLine("**Gợi ý điều hành:** Đối chiếu bảng chi tiết bên dưới để ưu tiên nhập các nguyên liệu dưới định mức và đẩy combo cho nhóm món có biên lợi nhuận cao vào khung giờ thấp điểm.");
        return sb.ToString().Trim();
    }

    private static List<string> BuildFollowUpSuggestions(IReadOnlyList<string> activeSlices)
    {
        var suggestions = new List<string>();
        if (!activeSlices.Contains(AiAnalyticsSlices.MenuEngineering))
        {
            suggestions.Add("Top 8 món bán chạy và biên lợi nhuận gộp kỳ này?");
        }

        if (!activeSlices.Contains(AiAnalyticsSlices.Inventory))
        {
            suggestions.Add("Nguyên liệu nào sắp hết hàng trong 3 ngày tới?");
        }

        if (!activeSlices.Contains(AiAnalyticsSlices.Kitchen))
        {
            suggestions.Add("Phân tích thời gian ra món của bếp và lý do huỷ món?");
        }

        if (!activeSlices.Contains(AiAnalyticsSlices.Revenue))
        {
            suggestions.Add("So sánh doanh thu và khung giờ cao điểm 7 ngày gần nhất?");
        }

        if (!activeSlices.Contains(AiAnalyticsSlices.TablesPromos))
        {
            suggestions.Add("Hiệu quả khu vực bàn, lịch đặt bàn và khuyến mãi?");
        }

        if (suggestions.Count == 0)
        {
            suggestions.Add("So sánh doanh thu hôm nay với hôm qua chi tiết theo phương thức?");
            suggestions.Add("Món nào đang mở bán nhưng chưa có ai gọi trong 7 ngày qua?");
            suggestions.Add("Nguyên liệu nào cần nhập kho gấp hôm nay?");
        }

        return suggestions.Take(3).ToList();
    }

    private static string TranslateStockStatus(string status, decimal current, decimal min)
    {
        if (string.Equals(status, IngredientStockStatuses.Spoiled, StringComparison.OrdinalIgnoreCase))
        {
            return "Báo hỏng / Hết hạn";
        }

        if (string.Equals(status, IngredientStockStatuses.OutOfStock, StringComparison.OrdinalIgnoreCase) || current <= 0)
        {
            return "Hết hàng";
        }

        if (current <= min)
        {
            return "Dưới định mức";
        }

        return "An toàn";
    }

    public static string FormatVnd(decimal amount) =>
        string.Format(CultureInfo.InvariantCulture, "{0:N0} đ", Math.Round(amount, 0, MidpointRounding.AwayFromZero))
            .Replace(',', '.');
}
