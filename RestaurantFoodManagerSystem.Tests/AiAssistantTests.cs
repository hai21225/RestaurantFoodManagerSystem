using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RestaurantFoodManagerSystem.Application.DTO.Ai;
using RestaurantFoodManagerSystem.Application.Services.Ai;
using RestaurantFoodManagerSystem.Infrastructure.Ai;
using RestaurantFoodManagerSystem.Infrastructure.Auth;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;
using Xunit;

namespace RestaurantFoodManagerSystem.Tests;

public sealed class AiAssistantServiceTests : TestBase
{
    [Fact]
    public void RuntimeConfigStore_NormalizesNgrokUrl_AndMasksApiKey()
    {
        var store = CreateMemoryConfigStore();

        var snapshot = store.Update(
            "https://demo-qwen.ngrok-free.app/v1/chat/completions/",
            "Qwen/Qwen2.5-14B-Instruct",
            "sk-secret-kaggle-9876");

        Assert.Equal("https://demo-qwen.ngrok-free.app", snapshot.BaseUrl);
        Assert.Equal("Qwen/Qwen2.5-14B-Instruct", snapshot.Model);
        Assert.Equal("****9876", snapshot.GetMaskedApiKey());
        Assert.Equal("runtime", snapshot.Source);
    }

    [Fact]
    public async Task QwenClient_SendsNgrokHeader_AndStripsThinkingBlocks()
    {
        HttpRequestMessage? captured = null;
        var handler = new DelegateHttpMessageHandler((req, _) =>
        {
            captured = req;
            if (req.RequestUri!.AbsolutePath.EndsWith("/v1/models", StringComparison.Ordinal))
            {
                return JsonResponse(new
                {
                    data = new[] { new { id = "Qwen/Qwen3-8B" } }
                });
            }

            return JsonResponse(new
            {
                choices = new[]
                {
                    new
                    {
                        message = new
                        {
                            role = "assistant",
                            content = "<think>Đang suy nghĩ nội bộ...</think>\n**Điểm chính:** Doanh thu tăng trưởng tốt."
                        }
                    }
                }
            });
        });

        var store = CreateMemoryConfigStore("https://kaggle-tunnel.ngrok-free.app/v1", "Qwen/Qwen3-8B", "secret-token");
        var client = new QwenOpenAiClient(
            new SingleHandlerHttpClientFactory(handler),
            store,
            NullLogger<QwenOpenAiClient>.Instance);

        var ping = await client.PingAndListModelsAsync();
        Assert.True(ping.Reachable);
        Assert.Contains("Qwen/Qwen3-8B", ping.AvailableModels);
        Assert.NotNull(captured);
        Assert.True(captured!.Headers.Contains("ngrok-skip-browser-warning"));
        Assert.Equal("Bearer", captured.Headers.Authorization?.Scheme);

        var chat = await client.ChatAsync([new QwenChatMessage("user", "Xin chào")]);
        Assert.True(chat.Success);
        Assert.DoesNotContain("<think>", chat.Content);
        Assert.Equal("**Điểm chính:** Doanh thu tăng trưởng tốt.", chat.Content);
    }

    [Fact]
    public async Task QwenClient_StreamChatAsync_StreamsSseChunks_AndFiltersSplitThinkTags()
    {
        var ssePayload = string.Join("\n\n", new[]
        {
            "data: {\"choices\":[{\"delta\":{\"content\":\"<thi\"}}]}",
            "data: {\"choices\":[{\"delta\":{\"content\":\"nk>Suy luận nội bộ ẩn</thi\"}}]}",
            "data: {\"choices\":[{\"delta\":{\"content\":\"nk>\\nDoanh thu \"}}]}",
            "data: {\"choices\":[{\"delta\":{\"content\":\"tăng 15%!\"}}]}",
            "data: [DONE]",
            ""
        });

        var handler = new DelegateHttpMessageHandler((_, _) =>
        {
            var res = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8)
            };
            res.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return res;
        });

        var store = CreateMemoryConfigStore("https://stream-kaggle.ngrok-free.app", "Qwen/Qwen3-8B");
        var client = new QwenOpenAiClient(
            new SingleHandlerHttpClientFactory(handler),
            store,
            NullLogger<QwenOpenAiClient>.Instance);

        var deltas = new List<string>();
        var statuses = new List<string>();
        var result = await client.StreamChatAsync(
            [new QwenChatMessage("user", "Phân tích nhanh")],
            chunk => { deltas.Add(chunk); return ValueTask.CompletedTask; },
            status => { statuses.Add(status); return ValueTask.CompletedTask; });

        Assert.True(result.Success);
        Assert.NotEmpty(statuses);
        Assert.Equal(new[] { "Doanh thu ", "tăng 15%!" }, deltas);
        Assert.Equal("Doanh thu tăng 15%!", result.Content);
    }

    [Theory]
    [InlineData("length")]
    [InlineData("content_filter")]
    public async Task QwenClient_RejectsIncompleteOrFilteredResponses(string finishReason)
    {
        var client = CreateClientWithReply("Nội dung chưa hoàn tất", finishReason);
        var result = await client.ChatAsync([new QwenChatMessage("user", "Gợi ý món")]);
        Assert.False(result.Success);
        Assert.Equal("incomplete_response", result.ErrorReason);
        Assert.Empty(result.Content);
    }

    [Fact]
    public async Task MenuAdvisor_StreamConsultAsync_EmitsOnlyValidatedAdvice_AndHidesComboDelimiter()
    {
        var seeded = await SeedMenuAdvisorDatasetAsync();

        var client = CreateClientWithReply(JsonSerializer.Serialize(new
        {
            recommendations = new[] { new { sizeId = seeded.SafeMainSizeId, reason = "Phù hợp sở thích món gà" } }
        }));

        var advisor = new AiMenuAdvisorService(Db, client);
        var streamedText = new StringBuilder();
        MenuConsultResponse? donePayload = null;

        await advisor.StreamConsultAsync(
            new MenuConsultRequest { Prompt = "2 người dị ứng đậu phộng", PartySize = 2 },
            (evt, payload) =>
            {
                if (evt == "delta")
                {
                    var json = JsonSerializer.SerializeToElement(payload);
                    if (json.TryGetProperty("text", out var tProp) || json.TryGetProperty("Text", out tProp))
                    {
                        streamedText.Append(tProp.GetString());
                    }
                }
                else if (evt == "done" && payload is MenuConsultResponse final)
                {
                    donePayload = final;
                }
                return ValueTask.CompletedTask;
            });

        var visible = streamedText.ToString();
        Assert.Empty(visible);
        Assert.DoesNotContain("99 phần", visible);
        Assert.DoesNotContain("<<<COMBO>>>", visible);
        Assert.DoesNotContain("sizeId", visible);
        Assert.NotNull(donePayload);
        Assert.Single(donePayload!.Recommendations);
        Assert.Equal(seeded.SafeMainSizeId, donePayload.Recommendations[0].SizeId);
        Assert.Equal(120_000m, donePayload.Recommendations[0].UnitPrice);
        Assert.Contains("sở thích", donePayload.Recommendations[0].Reason);
    }

    [Fact]
    public async Task AdminAnalytics_EvaluatesAllFiveSlices_AndFallsBackGracefullyWhenNgrokOffline()
    {
        await SeedOperationalDatasetAsync();

        // 1) Kịch bản Qwen trực tuyến
        var onlineClient = CreateClientWithReply("### Điểm chính\n- Doanh thu đạt 350.000 đ, bò cần nhập gấp.");
        var parser = new AiIntentParser(onlineClient);
        var service = new AiAdminAnalyticsService(Db, parser, onlineClient);

        var qwenRes = await service.AnalyzeAsync(new AdminAnalyzeRequest
        {
            Prompt = "Phân tích tổng quan sức khoẻ vận hành 7 ngày gần nhất"
        });

        Assert.Equal("qwen", qwenRes.AiMode);
        Assert.Equal(5, qwenRes.ResolvedSlices.Count);
        Assert.NotEmpty(qwenRes.Metrics);
        Assert.NotEmpty(qwenRes.Tables);
        Assert.Contains("350.000", qwenRes.Metrics[0].Value);

        // 2) Kịch bản tunnel ngrok sập (502 Bad Gateway) ⇒ tự động rơi về bộ tổng hợp C# định lượng
        var offlineHandler = new DelegateHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = new StringContent("ngrok tunnel offline")
            });
        var offlineStore = CreateMemoryConfigStore("https://dead-tunnel.ngrok-free.app");
        var offlineClient = new QwenOpenAiClient(
            new SingleHandlerHttpClientFactory(offlineHandler),
            offlineStore,
            NullLogger<QwenOpenAiClient>.Instance);

        var fallbackService = new AiAdminAnalyticsService(Db, new AiIntentParser(offlineClient), offlineClient);
        var fallbackRes = await fallbackService.AnalyzeAsync(new AdminAnalyzeRequest
        {
            Prompt = "Kiểm tra tồn kho nguyên liệu và tốc độ bếp hôm nay"
        });

        Assert.Equal("fallback", fallbackRes.AiMode);
        Assert.Equal("http_502", fallbackRes.FallbackReason);
        Assert.Contains(AiAnalyticsSlices.Inventory, fallbackRes.ResolvedSlices);
        Assert.Contains(AiAnalyticsSlices.Kitchen, fallbackRes.ResolvedSlices);
        Assert.Contains("Thịt bò thăn", fallbackRes.Answer);
    }

    [Fact]
    public async Task MenuAdvisor_FiltersAllergensInRecipeIngredients_ExcludesOutOfStock_AndUsesCurrentPrices()
    {
        var seeded = await SeedMenuAdvisorDatasetAsync();

        // Giả lập Qwen cố tình trả cả sizeId bị lọc dị ứng hoặc không tồn tại (99999) + sizeId hợp lệ
        var qwenJson = JsonSerializer.Serialize(new
        {
            recommendations = new[]
            {
                new { sizeId = 99999, reason = "Món ảo không có thật" },
                new { sizeId = seeded.PeanutDishSizeId, reason = "Món có đậu phộng trong công thức" },
                new { sizeId = seeded.SafeMainSizeId, reason = "Món chính an toàn, giàu dinh dưỡng" },
                new { sizeId = seeded.SafeDrinkSizeId, reason = "Trà thanh nhiệt dùng kèm" }
            }
        });

        var qwenClient = CreateClientWithReply(qwenJson);
        var advisor = new AiMenuAdvisorService(Db, qwenClient);

        var response = await advisor.ConsultAsync(new MenuConsultRequest
        {
            Prompt = "Nhóm 2 người bị dị ứng đậu phộng, ngân sách 350k",
            PartySize = 2
        });

        Assert.Equal("qwen", response.AiMode);
        Assert.Equal(2, response.ResolvedPartySize);
        Assert.Equal(350_000m, response.ResolvedBudget);
        Assert.Contains("dau phong", response.AppliedExclusions);

        // Tuyệt đối không lọt món chứa đậu phộng, món hết kho hoặc sizeId ảo
        var returnedSizeIds = response.Recommendations.Select(x => x.SizeId).ToList();
        Assert.DoesNotContain(99999, returnedSizeIds);
        Assert.DoesNotContain(seeded.PeanutDishSizeId, returnedSizeIds);
        Assert.DoesNotContain(seeded.OutOfStockSizeId, returnedSizeIds);
        Assert.Contains(seeded.SafeMainSizeId, returnedSizeIds);
        Assert.Contains(seeded.SafeDrinkSizeId, returnedSizeIds);

        Assert.Equal(120_000m, response.Recommendations.Single(x => x.SizeId == seeded.SafeMainSizeId).UnitPrice);
        Assert.Equal(35_000m, response.Recommendations.Single(x => x.SizeId == seeded.SafeDrinkSizeId).UnitPrice);
        Assert.Equal(0m, response.ComboSubtotal); Assert.Null(response.MatchedPromotion);
        Assert.Equal(0m, response.EstimatedPayable);

        // Đảm bảo JSON trả ra không bao giờ chứa từ khoá nhạy cảm nội bộ (cogs / grossProfit)
        var rawJson = JsonSerializer.Serialize(response);
        Assert.DoesNotContain("cogs", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("grossProfit", rawJson, StringComparison.OrdinalIgnoreCase);
    }

    private async Task SeedOperationalDatasetAsync()
    {
        var nowUtc = DateTime.UtcNow;

        var user = new Users
        {
            UserName = "admin-ai-seed",
            UserPassword = "x",
            UserFullName = "Admin AI",
            UserEmail = "admin-ai@test.local",
            UserPhone = "0900000001",
            IsActive = true,
            TokenVersion = 1,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc
        };
        Db.Users.Add(user);

        var area = new TableArea { AreaName = "Sân vườn Sahara", Description = "Ngoài trời", DisplayOrder = 1, IsActive = true };
        Db.TableAreas.Add(area);
        await Db.SaveChangesAsync();

        var table = new RestaurantTable
        {
            TableNumber = "SV-01",
            Capacity = 4,
            AreaId = area.AreaId,
            Status = "Available",
            IsActive = true
        };
        Db.RestaurantTables.Add(table);

        var cat = new Category { CategoryName = "Món chính", CategoryDescription = "Chính", DisplayOrder = 1, IsActive = true, CreatedAt = nowUtc, UpdatedAt = nowUtc };
        Db.Categories.Add(cat);
        await Db.SaveChangesAsync();

        var food = new Food
        {
            CategoryId = cat.CategoryId,
            FoodName = "Bò lúc lắc Sahara",
            FoodDescription = "Thăn bò Úc áp chảo",
            FoodPrice = 175_000m,
            IsActive = true,
            IsAvailable = true,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc
        };
        Db.Foods.Add(food);
        await Db.SaveChangesAsync();

        var size = new FoodSize
        {
            FoodId = food.FoodId,
            SizeName = "Vừa",
            SizePrice = 175_000m,
            IsActive = true,
            IsDefault = true,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc
        };
        Db.FoodSizes.Add(size);

        var beef = new Ingredient
        {
            Name = "Thịt bò thăn",
            Unit = "kg",
            MinimumStock = 5m,
            IsActive = true,
            StockStatus = IngredientStockStatuses.Available
        };
        Db.Ingredients.Add(beef);
        await Db.SaveChangesAsync();

        // Tồn kho thấp (2kg < min 5kg) + có giao dịch tiêu hao để kích hoạt cảnh báo dự báo cạn kho
        Db.Inventories.Add(new Inventory { IngredientId = beef.IngredientId, Quanlity = 2m, UpdatedAt = nowUtc });
        Db.InventoryTransactions.Add(new InventoryTransaction
        {
            IngredientId = beef.IngredientId,
            Type = "Sale",
            Quanlity = 14m,
            QuanlityBefore = 16m,
            QuanlityAfter = 2m,
            Unit = "kg",
            CreatedAt = nowUtc.AddDays(-2),
            CreatedBy = user.Id
        });

        var recipe = new Recipe { SizeId = size.SizeId, Name = "Công thức chuẩn", Version = "1.0", IsActive = true };
        Db.Recipes.Add(recipe);
        await Db.SaveChangesAsync();

        Db.RecipeIngredients.Add(new RecipeIngredient { RecipeId = recipe.RecipeId, IngredientId = beef.IngredientId, Quanlity = 0.2m });

        var promo = new Promotion
        {
            Name = "Ưu đãi Tuần lễ Vàng",
            Description = "Giảm 10%",
            DiscountType = "Percent",
            DiscountValue = 10m,
            StartAt = nowUtc.AddDays(-5),
            EndAt = nowUtc.AddDays(5),
            MinimumOrderAmount = 100_000m,
            MaxDiscountAmount = 100_000m,
            IsActive = true
        };
        Db.Promotions.Add(promo);
        await Db.SaveChangesAsync();

        var order = new Order
        {
            TableId = table.TableId,
            Status = OrderStatuses.Paid,
            Subtotal = 350_000m,
            DiscountAmount = 35_000m,
            TotalAmount = 350_000m,
            PromotionId = promo.Id,
            CreatedBy = user.Id,
            CreatedAt = nowUtc.AddHours(-2),
            UpdatedAt = nowUtc.AddHours(-1)
        };
        Db.Orders.Add(order);
        await Db.SaveChangesAsync();

        Db.OrderItems.Add(new OrderItem
        {
            OrderId = order.OrderId,
            SizeId = size.SizeId,
            Quanlity = 2,
            UnitPrice = 175_000m,
            Status = "Completed",
            CreatedAt = nowUtc.AddHours(-2)
        });

        Db.Payments.Add(new Payment
        {
            OrderId = order.OrderId,
            Amount = 350_000m,
            PaymentMethod = "MoMo",
            Provider = "MoMo",
            Status = PaymentStatuses.Paid,
            TransactionCode = $"TX-{Guid.NewGuid():N}"[..16],
            PaidAt = nowUtc.AddHours(-1),
            CreatedAt = nowUtc.AddHours(-1),
            CreatedBy = user.Id
        });

        Db.KitchenOrders.Add(new KitchenOrder
        {
            OrderId = order.OrderId,
            Status = KitchenStatuses.Completed,
            SentAt = nowUtc.AddMinutes(-90),
            StartedAt = nowUtc.AddMinutes(-85),
            CompletedAt = nowUtc.AddMinutes(-65),
            Priority = 1
        });

        Db.TableReservations.Add(new TableReservation
        {
            TableId = table.TableId,
            CustomerName = "Nguyễn Văn A",
            CustomerPhone = "0909123456",
            PartySize = 4,
            ReservedFrom = nowUtc.AddHours(-2),
            ReservedTo = nowUtc,
            Status = TableReservationStatuses.Completed,
            CreatedAt = nowUtc.AddDays(-1),
            UpdatedAt = nowUtc
        });

        await Db.SaveChangesAsync();
    }

    private async Task<(int PeanutDishSizeId, int OutOfStockSizeId, int SafeMainSizeId, int SafeDrinkSizeId)> SeedMenuAdvisorDatasetAsync()
    {
        var nowUtc = DateTime.UtcNow;

        var mainCat = new Category { CategoryName = "Món chính", CategoryDescription = "", DisplayOrder = 1, IsActive = true, CreatedAt = nowUtc, UpdatedAt = nowUtc };
        var drinkCat = new Category { CategoryName = "Đồ uống", CategoryDescription = "", DisplayOrder = 2, IsActive = true, CreatedAt = nowUtc, UpdatedAt = nowUtc };
        Db.Categories.AddRange(mainCat, drinkCat);
        await Db.SaveChangesAsync();

        var peanutIng = new Ingredient { Name = "Đậu phộng rang", Unit = "kg", MinimumStock = 1m, IsActive = true, StockStatus = IngredientStockStatuses.Available };
        var chickenIng = new Ingredient { Name = "Ức gà phi lê", Unit = "kg", MinimumStock = 1m, IsActive = true, StockStatus = IngredientStockStatuses.Available };
        var teaIng = new Ingredient { Name = "Trà sen", Unit = "kg", MinimumStock = 0.5m, IsActive = true, StockStatus = IngredientStockStatuses.Available };
        var lobsterIng = new Ingredient { Name = "Tôm hùm", Unit = "kg", MinimumStock = 2m, IsActive = true, StockStatus = IngredientStockStatuses.OutOfStock };
        Db.Ingredients.AddRange(peanutIng, chickenIng, teaIng, lobsterIng);
        await Db.SaveChangesAsync();

        Db.Inventories.AddRange(
            new Inventory { IngredientId = peanutIng.IngredientId, Quanlity = 5m, UpdatedAt = nowUtc },
            new Inventory { IngredientId = chickenIng.IngredientId, Quanlity = 10m, UpdatedAt = nowUtc },
            new Inventory { IngredientId = teaIng.IngredientId, Quanlity = 4m, UpdatedAt = nowUtc },
            new Inventory { IngredientId = lobsterIng.IngredientId, Quanlity = 0m, UpdatedAt = nowUtc });

        // Món 1: Tên không nhắc tới đậu phộng nhưng công thức có Đậu phộng rang ⇒ phải bị loại khi khách dị ứng đậu phộng
        var goiCuon = new Food { CategoryId = mainCat.CategoryId, FoodName = "Gỏi cuốn đặc biệt", FoodDescription = "Thanh mát", FoodPrice = 85_000m, IsActive = true, IsAvailable = true, CreatedAt = nowUtc, UpdatedAt = nowUtc };
        // Món 2: Hết hàng trong kho ⇒ phải bị loại
        var tomHum = new Food { CategoryId = mainCat.CategoryId, FoodName = "Tôm hùm bỏ lò", FoodDescription = "Hảo hạng", FoodPrice = 450_000m, IsActive = true, IsAvailable = true, CreatedAt = nowUtc, UpdatedAt = nowUtc };
        // Món 3: Món chính an toàn
        var gaApChao = new Food { CategoryId = mainCat.CategoryId, FoodName = "Gà áp chảo thảo mộc", FoodDescription = "Thơm mềm", FoodPrice = 120_000m, IsActive = true, IsAvailable = true, CreatedAt = nowUtc, UpdatedAt = nowUtc };
        // Món 4: Đồ uống an toàn
        var traSen = new Food { CategoryId = drinkCat.CategoryId, FoodName = "Trà sen vàng", FoodDescription = "Thanh nhiệt", FoodPrice = 35_000m, IsActive = true, IsAvailable = true, CreatedAt = nowUtc, UpdatedAt = nowUtc };

        Db.Foods.AddRange(goiCuon, tomHum, gaApChao, traSen);
        await Db.SaveChangesAsync();

        var sPeanut = new FoodSize { FoodId = goiCuon.FoodId, SizeName = "Phần", SizePrice = 85_000m, IsActive = true, IsDefault = true, CreatedAt = nowUtc, UpdatedAt = nowUtc };
        var sOos = new FoodSize { FoodId = tomHum.FoodId, SizeName = "Phần", SizePrice = 450_000m, IsActive = true, IsDefault = true, CreatedAt = nowUtc, UpdatedAt = nowUtc };
        var sSafeMain = new FoodSize { FoodId = gaApChao.FoodId, SizeName = "Phần", SizePrice = 120_000m, IsActive = true, IsDefault = true, CreatedAt = nowUtc, UpdatedAt = nowUtc };
        var sSafeDrink = new FoodSize { FoodId = traSen.FoodId, SizeName = "Ly", SizePrice = 35_000m, IsActive = true, IsDefault = true, CreatedAt = nowUtc, UpdatedAt = nowUtc };
        Db.FoodSizes.AddRange(sPeanut, sOos, sSafeMain, sSafeDrink);
        await Db.SaveChangesAsync();

        var r1 = new Recipe { SizeId = sPeanut.SizeId, Name = "CT1", Version = "1.0", IsActive = true };
        var r2 = new Recipe { SizeId = sOos.SizeId, Name = "CT2", Version = "1.0", IsActive = true };
        var r3 = new Recipe { SizeId = sSafeMain.SizeId, Name = "CT3", Version = "1.0", IsActive = true };
        var r4 = new Recipe { SizeId = sSafeDrink.SizeId, Name = "CT4", Version = "1.0", IsActive = true };
        Db.Recipes.AddRange(r1, r2, r3, r4);
        await Db.SaveChangesAsync();

        Db.RecipeIngredients.AddRange(
            new RecipeIngredient { RecipeId = r1.RecipeId, IngredientId = peanutIng.IngredientId, Quanlity = 0.05m },
            new RecipeIngredient { RecipeId = r2.RecipeId, IngredientId = lobsterIng.IngredientId, Quanlity = 0.5m },
            new RecipeIngredient { RecipeId = r3.RecipeId, IngredientId = chickenIng.IngredientId, Quanlity = 0.25m },
            new RecipeIngredient { RecipeId = r4.RecipeId, IngredientId = teaIng.IngredientId, Quanlity = 0.02m });

        Db.Promotions.Add(new Promotion
        {
            Name = "Giảm 10% đơn từ 200k",
            Description = "Áp dụng toàn thực đơn",
            DiscountType = "Percent",
            DiscountValue = 10m,
            StartAt = nowUtc.AddDays(-1),
            EndAt = nowUtc.AddDays(5),
            MinimumOrderAmount = 200_000m,
            MaxDiscountAmount = 50_000m,
            IsActive = true
        });

        await Db.SaveChangesAsync();
        return (sPeanut.SizeId, sOos.SizeId, sSafeMain.SizeId, sSafeDrink.SizeId);
    }

    private static AiRuntimeConfigStore CreateMemoryConfigStore(
        string baseUrl = "",
        string model = "Qwen/Qwen2.5-7B-Instruct",
        string apiKey = "")
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ai:BaseUrl"] = baseUrl,
                ["Ai:Model"] = model,
                ["Ai:ApiKey"] = apiKey,
                ["Ai:RuntimeConfigPath"] = "memory"
            })
            .Build();

        return new AiRuntimeConfigStore(config, NullLogger<AiRuntimeConfigStore>.Instance);
    }

    private static QwenOpenAiClient CreateClientWithReply(string assistantContent, string finishReason = "stop")
    {
        var handler = new DelegateHttpMessageHandler((_, _) => JsonResponse(new
        {
            choices = new[]
            {
                new { message = new { role = "assistant", content = assistantContent }, finish_reason = finishReason }
            }
        }));
        var store = CreateMemoryConfigStore("https://mock-kaggle.ngrok-free.app");
        return new QwenOpenAiClient(
            new SingleHandlerHttpClientFactory(handler),
            store,
            NullLogger<QwenOpenAiClient>.Instance);
    }

    private static HttpResponseMessage JsonResponse(object payload) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

    private sealed class SingleHandlerHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        public SingleHandlerHttpClientFactory(HttpMessageHandler handler) => _handler = handler;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class DelegateHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> _fn;
        public DelegateHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> fn) => _fn = fn;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_fn(request, cancellationToken));
    }
}

public sealed class IsolatedAiApiFactory : RestaurantApiFactory
{
    public IsolatedAiApiFactory() : base(enforce: true)
    {
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Ai:RuntimeConfigPath", "memory");
        builder.UseSetting("Ai:BaseUrl", "");
    }
}

public sealed class AiAssistantHttpTests : IClassFixture<IsolatedAiApiFactory>
{
    private readonly IsolatedAiApiFactory _factory;

    public AiAssistantHttpTests(IsolatedAiApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AdminEndpoints_RequireAdminRole_WhileMenuConsultAllowsAnonymous()
    {
        using var anon = _factory.CreateClient();

        // Anonymous bị chặn 401 ở mọi API quản trị AI (cả thường lẫn stream)
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/ai/config")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsJsonAsync("/api/ai/admin/analyze", new { prompt = "Doanh thu hôm nay" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsJsonAsync("/api/ai/admin/analyze/stream", new { prompt = "Doanh thu hôm nay" })).StatusCode);

        // Nhưng khách vãng lai gọi tư vấn thực đơn (cả thường lẫn stream SSE) thành công 200 OK
        Assert.Equal(HttpStatusCode.OK, (await anon.PostAsJsonAsync("/api/ai/guest-session", new { })).StatusCode);
        var guestConversation = await (await anon.PostAsJsonAsync("/api/ai/conversations", new { type = "MenuConsult" })).Content.ReadFromJsonAsync<AiConversationSummary>();
        Assert.NotNull(guestConversation);
        var menuRes = await anon.PostAsJsonAsync("/api/ai/menu/consult", new
        {
            conversationId = guestConversation!.Id,
            clientRequestId = Guid.NewGuid(),
            prompt = "Gợi ý thực đơn cho 2 người không ăn cay",
            partySize = 2
        });
        Assert.Equal(HttpStatusCode.OK, menuRes.StatusCode);

        var menuStreamRes = await anon.PostAsJsonAsync("/api/ai/menu/consult/stream", new
        {
            conversationId = guestConversation!.Id,
            clientRequestId = Guid.NewGuid(),
            prompt = "Gợi ý thực đơn cho 2 người không ăn cay",
            partySize = 2
        });
        Assert.Equal(HttpStatusCode.OK, menuStreamRes.StatusCode);
        Assert.Equal("text/event-stream", menuStreamRes.Content.Headers.ContentType?.MediaType);
        var menuSseBody = await menuStreamRes.Content.ReadAsStringAsync();
        Assert.Contains("event: meta", menuSseBody);
        Assert.Contains("event: done", menuSseBody);

        // Phục vụ / Thu ngân / Đầu bếp / Khách hàng đăng nhập bị chặn 403 trên API BI của Admin
        foreach (var role in new[] { AuthPolicies.Roles.Waiter, AuthPolicies.Roles.Cashier, AuthPolicies.Roles.Chef, AuthPolicies.Roles.Customer })
        {
            using var nonAdmin = CreateAuthenticatedClient(role);
            Assert.Equal(HttpStatusCode.Forbidden, (await nonAdmin.GetAsync("/api/ai/config")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await nonAdmin.PostAsJsonAsync("/api/ai/admin/analyze", new { prompt = "Giá vốn món ăn" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await nonAdmin.PostAsJsonAsync("/api/ai/admin/analyze/stream", new { prompt = "Giá vốn món ăn" })).StatusCode);
        }

        // Admin truy cập cấu hình và phân tích SSE thành công
        using var admin = CreateAuthenticatedClient(AuthPolicies.Roles.Admin);
        var updateCfg = await admin.PutAsJsonAsync("/api/ai/config", new
        {
            baseUrl = "",
            model = "Qwen/Qwen2.5-7B-Instruct",
            apiKey = "secret-admin-key-1234"
        });
        Assert.Equal(HttpStatusCode.OK, updateCfg.StatusCode);
        var cfgJson = await updateCfg.Content.ReadFromJsonAsync<AiConfigResponse>();
        Assert.NotNull(cfgJson);
        Assert.True(cfgJson!.HasApiKey);
        Assert.Equal("****1234", cfgJson.MaskedApiKey);

        var adminConversation = await (await admin.PostAsJsonAsync("/api/ai/conversations", new { type = "AdminAnalytics" })).Content.ReadFromJsonAsync<AiConversationSummary>();
        Assert.NotNull(adminConversation);
        var analyzeStreamRes = await admin.PostAsJsonAsync("/api/ai/admin/analyze/stream", new
        {
            conversationId = adminConversation!.Id,
            clientRequestId = Guid.NewGuid(),
            prompt = "Tổng quan doanh thu và tồn kho hôm nay"
        });
        Assert.Equal(HttpStatusCode.OK, analyzeStreamRes.StatusCode);
        Assert.Equal("text/event-stream", analyzeStreamRes.Content.Headers.ContentType?.MediaType);
        var adminSseBody = await analyzeStreamRes.Content.ReadAsStringAsync();
        Assert.Contains("event: meta", adminSseBody);
        Assert.Contains("event: delta", adminSseBody);
        Assert.Contains("event: done", adminSseBody);
    }

    private HttpClient CreateAuthenticatedClient(string role)
    {
        var client = _factory.CreateClient();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tokenService = scope.ServiceProvider.GetRequiredService<TokenService>();

        var suffix = Guid.NewGuid().ToString("N");
        var user = new Users
        {
            UserName = $"ai-http-{role.ToLowerInvariant()}-{suffix}",
            UserPassword = "not-used",
            UserFullName = $"AI Test {role}",
            UserEmail = $"ai-http-{suffix}@test.local",
            UserPhone = "0000000000",
            IsActive = true,
            TokenVersion = 1,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.Users.Add(user);
        db.SaveChanges();

        var token = tokenService.CreateToken(
            new UserDto
            {
                UserId = user.Id,
                UserName = user.UserName,
                FullName = user.UserFullName,
                TokenVersion = user.TokenVersion
            },
            [role]);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
