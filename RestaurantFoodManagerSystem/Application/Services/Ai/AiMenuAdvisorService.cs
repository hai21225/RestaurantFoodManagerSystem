using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RestaurantFoodManagerSystem.Application.DTO.Ai;
using RestaurantFoodManagerSystem.Infrastructure.Ai;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;
using RestaurantFoodManagerSystem.Application.Services.Order;

namespace RestaurantFoodManagerSystem.Application.Services.Ai;

/// <summary>Tư vấn các lựa chọn độc lập; không lập combo, giữ kho hoặc tạo đơn.</summary>
public sealed partial class AiMenuAdvisorService(AppDbContext db, IQwenOpenAiClient qwenClient)
{
    public const string Disclaimer = "Gợi ý mang tính tham khảo, chưa giữ món. Khả năng phục vụ và giá được xác nhận khi đặt món.";
    private static readonly Dictionary<string, string[]> AllergenKeywordExpansions = new(StringComparer.Ordinal)
    {
        ["cay"] = ["cay", "ot", "sa te", "tieu", "mala", "kim chi"],
        ["hai san"] = ["hai san", "tom", "cua", "muc", "ngheu", "so", "hau", "bach tuoc", "ca hoi", "ca"],
        ["tom"] = ["tom", "mam tom"],
        ["cua"] = ["cua", "ghe"],
        ["dau phong"] = ["dau phong", "lac", "bo dau phong"],
        ["hanh"] = ["hanh", "hanh la", "hanh tay", "hanh phi"],
        ["toi"] = ["toi", "bo toi"],
        ["sua"] = ["sua", "pho mai", "cheese", "kem", "whipping", "bo sua"],
        ["trung"] = ["trung", "trung ga", "trung muoi"],
        ["bo"] = ["bo", "thit bo", "bo my", "bo tai", "bo vien", "nam bo"]
    };


    public async Task<MenuConsultResponse> ConsultAsync(MenuConsultRequest request, CancellationToken ct = default)
    {
        var prompt = (request.Prompt ?? string.Empty).Trim();
        if (prompt.Length > 1000) throw new ArgumentException("Yêu cầu tư vấn món không được vượt quá 1000 ký tự.");
        var normalized = AiIntentParser.NormalizeSearchText(prompt);
        var party = ResolvePartySize(request.PartySize, normalized);
        var budget = request.ContextResolved ? request.Budget : ResolveBudget(request.Budget, normalized);
        var exclusions = request.ContextResolved ? request.ExcludedAllergens ?? [] : ResolveExclusions(request.ExcludedAllergens, normalized);
        var preferences = request.ContextResolved ? request.Preferences ?? [] : ResolvePreferences(request.Preferences, normalized);
        var response = new MenuConsultResponse
        {
            ResultFormat = "recommendations", AiMode = "local", ResolvedPartySize = party,
            ResolvedBudget = budget, AppliedExclusions = exclusions,
            SuggestedFollowUps = ["Gợi ý món khác phù hợp", "Có món rau hoặc món hấp nào?", "Gợi ý thêm đồ uống"]
        };
        MenuConsultResponse Finish(string text)
        {
            response.Answer = text + "\n\n" + Disclaimer;
            return response;
        }
        var catalog = await LoadCandidatesAsync(exclusions, null, ct);
        if (catalog.Count == 0)
        {
            response.FallbackReason = "no_orderable_menu";
            return Finish("Hiện chưa có món còn phục vụ phù hợp với bộ lọc của bạn. Bạn có thể điều chỉnh yêu cầu hoặc nhờ nhân viên hỗ trợ.");
        }
        var messages = new List<QwenChatMessage>
        {
            new("system", """
            Bạn là trợ lý tư vấn món của nhà hàng Sahara. Chọn và ưu tiên món/size từ catalog hiện tại, mỗi đề xuất có lý do riêng dựa trên thông tin được cung cấp.
            Chỉ trả JSON hoàn chỉnh dạng {"recommendations":[{"sizeId":123,"reason":"Phù hợp sở thích món gà bạn đã nêu."}]}.
            Mỗi lý do chỉ giải thích đặc điểm hoặc sở thích liên quan tới đúng món đó; không nhắc món khác, khẩu phần, số khách hoặc cam kết ngân sách. Không suy ra size phù hợp nhóm từ số người.
            Mỗi sizeId là số nguyên thuộc catalog, xuất hiện tối đa một lần. Không trả quantity, tên/giá tự sinh, advice hoặc văn bản ngoài JSON.
            Không chọn số lượng, chia khẩu phần, ghép combo, tính tổng tiền hoặc bảo đảm đủ người/đủ ngân sách. Số khách và ngân sách chỉ tham khảo.
            Các món là lựa chọn độc lập, không phải đơn hàng. Không bịa nguyên liệu, công dụng sức khỏe hoặc bảo đảm an toàn dị ứng tuyệt đối.
            Các bộ lọc chọn nhanh là tùy chọn; yêu cầu kiêng trong câu khách và trạng thái hiện tại cũng phải được tôn trọng, kể cả thành phần ngoài nút chọn nhanh. Không yêu cầu khách chọn nút để được tư vấn.
            Giữ bộ lọc kiêng khem hiện tại. Lịch sử chỉ là ngữ cảnh; catalog hiện tại quyết định ID được chọn. Khi khách muốn đổi món, ưu tiên lựa chọn khác nếu phù hợp.
            """)
        };
        foreach (var turn in request.History ?? [])
        {
            if (!string.IsNullOrWhiteSpace(turn.Content))
                messages.Add(new(turn.Role == "assistant" ? "assistant" : "user",
                    turn.Role == "assistant" ? MenuConversationHistoryFormatter.FormatAssistant(turn) : turn.Content));
        }
        messages.Add(new("user", JsonSerializer.Serialize(new
        {
            partySize = party, referenceBudget = budget, exclusions = exclusions.Select(ExclusionLabel), preferences,
            catalog = catalog.Select(x => new { sizeId = x.SizeId, foodName = x.FoodName, sizeName = x.SizeName,
                category = x.CategoryName, unitPrice = x.UnitPrice, description = x.Description, ingredients = x.Ingredients }),
            request = string.IsNullOrEmpty(prompt) ? "Gợi ý món phù hợp với bộ lọc hiện tại." : prompt
        })));
        var result = await qwenClient.ChatAsync(messages, temperature: 0.25, maxTokens: 1800, ct);
        response.Model = result.Model; response.LatencyMs = result.LatencyMs;
        var selection = result.Success ? MenuRecommendationValidator.Parse(result.Content, catalog.Select(x => x.SizeId).ToHashSet()) : null;
        if (selection == null || selection.Count == 0)
        {
            response.AiMode = "error";
            response.FallbackReason = result.Success ? "invalid_selection" : result.ErrorReason ?? "provider_error";
            return Finish("Chưa thể tạo gợi ý món. Bạn vui lòng thử lại sau hoặc nhờ nhân viên hỗ trợ.");
        }
        // Đọc lại theo lô sau Qwen, gồm giá, phục vụ, filter và kho; không thay món đã hết bằng món khác.
        var current = (await LoadCandidatesAsync(exclusions, selection.Select(x => x.SizeId).ToList(), ct)).ToDictionary(x => x.SizeId);
        response.Recommendations = selection.Where(x => current.ContainsKey(x.SizeId)).Select(x =>
        {
            var dish = current[x.SizeId];
            return new MenuRecommendationDto { FoodId = dish.FoodId, FoodName = dish.FoodName, CategoryName = dish.CategoryName,
                FoodImageUrl = dish.FoodImageUrl, SizeId = dish.SizeId, SizeName = dish.SizeName, UnitPrice = dish.UnitPrice, Reason = x.Reason };
        }).ToList();
        response.AiMode = "qwen";
        if (response.Recommendations.Count == 0)
        {
            response.FallbackReason = "selected_items_unavailable";
            return Finish("Các món vừa được gợi ý hiện không còn phục vụ. Bạn có thể chủ động thử lại để tìm món khác.");
        }
        return Finish("Bạn có thể tham khảo các món sau."
            + (response.Recommendations.Count < selection.Count ? " Một số gợi ý vừa không còn phục vụ." : ""));
    }

    public async Task StreamConsultAsync(MenuConsultRequest request, Func<string, object, ValueTask> emitEvent, CancellationToken ct = default)
    {
        await emitEvent("status", new { message = "Đang tìm món phù hợp…" });
        var result = await ConsultAsync(request, ct);
        await emitEvent("done", result);
    }

    private async Task<List<MenuCandidate>> LoadCandidatesAsync(IReadOnlyList<string> exclusions, List<int>? selected, CancellationToken ct)
    {
        var query = from size in db.FoodSizes.AsNoTracking()
                    join food in db.Foods.AsNoTracking() on size.FoodId equals food.FoodId
                    join category in db.Categories.AsNoTracking() on food.CategoryId equals category.CategoryId
                    where size.IsActive && food.IsActive && food.IsAvailable && category.IsActive
                    select new { size.SizeId, size.SizeName, size.SizePrice, food.FoodId, food.FoodName,
                        food.FoodDescription, food.FoodImageUrl, category.CategoryName };
        if (selected != null) query = query.Where(x => selected.Contains(x.SizeId));
        var dishes = await query.OrderBy(x => x.FoodId).ThenBy(x => x.SizeId).ToListAsync(ct);
        var requirements = await OrderRecipeRequirements.LoadAsync(db, dishes.Select(x => x.SizeId).ToList(), ct);
        var ids = requirements.Values.SelectMany(x => x.Keys).Distinct().ToList();
        var ingredients = await db.Ingredients.AsNoTracking().Where(x => ids.Contains(x.IngredientId)).ToDictionaryAsync(x => x.IngredientId, ct);
        var stock = await db.Inventories.AsNoTracking().Where(x => ids.Contains(x.IngredientId)).ToDictionaryAsync(x => x.IngredientId, x => x.Quanlity, ct);
        var tokens = ExpandExclusionTokens(exclusions);
        var result = new List<MenuCandidate>();
        foreach (var dish in dishes)
        {
            if (!requirements.TryGetValue(dish.SizeId, out var recipe)
                || !MenuRecommendationAvailability.CanServeOne(recipe, stock,
                    id => ingredients.TryGetValue(id, out var ingredient) && ingredient.IsActive
                        && string.Equals(ingredient.StockStatus, IngredientStockStatuses.Available, StringComparison.OrdinalIgnoreCase))) continue;
            var names = recipe.Keys.Select(id => ingredients[id].Name).ToList();
            var text = AiIntentParser.NormalizeSearchText($"{dish.FoodName} {dish.FoodDescription} {dish.CategoryName} {string.Join(' ', names)}");
            if (MatchesAnyExclusion(text, tokens)) continue;
            result.Add(new(dish.FoodId, dish.FoodName, dish.FoodDescription, dish.FoodImageUrl,
                dish.CategoryName, dish.SizeId, dish.SizeName, dish.SizePrice, names));
        }
        return result;
    }

    private sealed record MenuCandidate(int FoodId, string FoodName, string Description, string? FoodImageUrl,
        string CategoryName, int SizeId, string SizeName, decimal UnitPrice, IReadOnlyList<string> Ingredients);

    public static int ResolvePartySize(int? explicitPartySize, string normalizedPrompt)
    {
        if (explicitPartySize is > 0)
        {
            return Math.Clamp(explicitPartySize.Value, 1, 30);
        }

        var match = PartySizeRegex().Match(normalizedPrompt);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var parsed))
        {
            return Math.Clamp(parsed, 1, 30);
        }

        if (normalizedPrompt.Contains("mot minh", StringComparison.Ordinal) ||
            normalizedPrompt.Contains("1 minh", StringComparison.Ordinal))
        {
            return 1;
        }

        if (normalizedPrompt.Contains("cap doi", StringComparison.Ordinal) ||
            normalizedPrompt.Contains("hen ho", StringComparison.Ordinal))
        {
            return 2;
        }

        return 2;
    }

    public static decimal? ResolveBudget(decimal? explicitBudget, string normalizedPrompt)
    {
        if (explicitBudget is > 0)
        {
            return explicitBudget.Value;
        }

        // Ví dụ: "1tr2", "1.5 trieu", "1 triệu"
        var millionMatch = MillionBudgetRegex().Match(normalizedPrompt);
        if (millionMatch.Success &&
            decimal.TryParse(millionMatch.Groups[1].Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var mil))
        {
            var tail = millionMatch.Groups[3].Success && int.TryParse(millionMatch.Groups[3].Value, out var t)
                ? t * 100_000m
                : 0m;
            return mil * 1_000_000m + tail;
        }

        // Ví dụ: "500k", "350 nghin", "400 ngan"
        var thousandMatch = ThousandBudgetRegex().Match(normalizedPrompt);
        if (thousandMatch.Success &&
            decimal.TryParse(thousandMatch.Groups[1].Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var k))
        {
            return k * 1_000m;
        }

        // Ví dụ: "500.000", "350000"
        var exactVndMatch = ExactVndRegex().Match(normalizedPrompt);
        if (exactVndMatch.Success)
        {
            var digits = exactVndMatch.Groups[1].Value.Replace(".", "").Replace(",", "");
            if (decimal.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var vnd) && vnd >= 20_000m)
            {
                return vnd;
            }
        }

        return null;
    }

    public static List<string> ResolveExclusions(List<string>? explicitExclusions, string normalizedPrompt)
    {
        normalizedPrompt = MenuRestrictionParser.NormalizeEatingPhrases(normalizedPrompt);
        var result = new List<string>();
        if (explicitExclusions is not null)
        {
            foreach (var raw in explicitExclusions)
            {
                var norm = MenuRestrictionParser.NormalizeIngredient(raw);
                if (!string.IsNullOrEmpty(norm) && !result.Contains(norm, StringComparer.Ordinal))
                {
                    result.Add(norm);
                }
            }
        }

        (string Label, string[] Triggers)[] rules =
        [
            ("cay", ["khong cay", "khong an cay", "kieng cay", "so cay", "it cay", "tre em"]),
            ("hai san", ["di ung hai san", "khong hai san", "kieng hai san", "khong an hai san"]),
            ("tom", ["di ung tom", "khong tom", "kieng tom", "khong an tom"]),
            ("cua", ["di ung cua", "khong cua", "kieng cua"]),
            ("dau phong", ["di ung dau phong", "khong dau phong", "kieng dau phong", "di ung lac", "khong lac", "khong an lac", "kieng lac"]),
            ("hanh", ["khong hanh", "kieng hanh", "ghet hanh", "bo hanh"]),
            ("toi", ["khong toi", "kieng toi"]),
            ("sua", ["di ung sua", "bat dung nap lactose", "khong sua", "kieng sua", "khong pho mai", "di ung pho mai", "kieng pho mai", "khong an pho mai"]),
            ("trung", ["di ung trung", "khong trung", "kieng trung"]),
            ("bo", ["khong an bo", "khong an thit bo", "di ung bo", "di ung thit bo", "kieng thit bo", "khong thit bo", "kieng bo"])
        ];

        foreach (var (label, triggers) in rules)
        {
            foreach (var trigger in triggers)
            {
                if (normalizedPrompt.Contains(trigger, StringComparison.Ordinal) &&
                    !result.Contains(label, StringComparer.Ordinal))
                {
                    result.Add(label);
                    break;
                }
            }
        }

        foreach (var key in AllergenKeywordExpansions.Keys)
        {
            if (Regex.IsMatch(normalizedPrompt, $@"\b(?:di ung|kieng|khong an)\s+{Regex.Escape(key)}\b")
                && !result.Contains(key, StringComparer.Ordinal)) result.Add(key);
        }

        foreach (var ingredient in MenuRestrictionParser.ExtractExclusions(normalizedPrompt))
            if (!result.Contains(ingredient, StringComparer.Ordinal)) result.Add(ingredient);

        return result;
    }

    public static List<string> ResolvePreferences(List<string>? explicitPrefs, string normalizedPrompt)
    {
        normalizedPrompt = MenuRestrictionParser.NormalizeEatingPhrases(normalizedPrompt);
        var restricted = ResolveExclusions(null, normalizedPrompt);
        var prefs = new List<string>();
        if (explicitPrefs is not null)
        {
            foreach (var p in explicitPrefs)
            {
                var norm = AiIntentParser.NormalizeSearchText(p);
                if (!string.IsNullOrEmpty(norm) && !prefs.Contains(norm, StringComparer.Ordinal))
                {
                    prefs.Add(norm);
                }
            }
        }

        string[] tasteTokens =
        [
            "lau", "nuong", "chay", "thanh dam", "salad", "rau", "ga", "heo", "bo", "ca",
            "hai san", "com", "mi", "bun", "pho", "sup", "trang mieng", "tra", "nuoc ep", "bia"
        ];

        foreach (var token in tasteTokens)
        {
            if (!restricted.Contains(token, StringComparer.Ordinal) && Regex.IsMatch(normalizedPrompt, $@"\b{Regex.Escape(token)}\b") &&
                !normalizedPrompt.Contains($"khong {token}", StringComparison.Ordinal) &&
                !normalizedPrompt.Contains($"kieng {token}", StringComparison.Ordinal) &&
                !normalizedPrompt.Contains($"di ung {token}", StringComparison.Ordinal) &&
                !Regex.IsMatch(normalizedPrompt, $@"\b(khong an|khong an thit|kieng thit) {Regex.Escape(token)}\b") &&
                !(token == "chay" && normalizedPrompt.Contains("ban chay", StringComparison.Ordinal)) &&
                !prefs.Contains(token, StringComparer.Ordinal))
            {
                prefs.Add(token);
            }
        }

        return prefs;
    }

    private static List<string> ExpandExclusionTokens(IReadOnlyList<string> exclusions)
    {
        var set = new List<string>();
        foreach (var ex in exclusions)
        {
            if (AllergenKeywordExpansions.TryGetValue(ex, out var expanded))
            {
                foreach (var item in expanded)
                {
                    if (!set.Contains(item, StringComparer.Ordinal))
                    {
                        set.Add(item);
                    }
                }
            }
            else if (!set.Contains(ex, StringComparer.Ordinal))
            {
                set.Add(ex);
            }
        }

        return set;
    }

    private static bool MatchesAnyExclusion(string searchableText, IReadOnlyList<string> tokens)
    {
        var padded = $" {searchableText} ";
        foreach (var token in tokens)
        {
            if (padded.Contains($" {token} ", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string ExclusionLabel(string key) => key switch
    {
        "bo" => "thịt bò", "cay" => "cay/ớt", "hai san" => "hải sản",
        "dau phong" => "đậu phộng", "hanh" => "hành", "toi" => "tỏi",
        "sua" => "sữa/phô mai", "trung" => "trứng", "tom" => "tôm", _ => key
    };

    [GeneratedRegex(@"\b(\d{1,2})\s*(nguoi|khach|dua|ban be|thanh vien)\b", RegexOptions.CultureInvariant)]
    private static partial Regex PartySizeRegex();

    [GeneratedRegex(@"\b(\d+(?:[.,]\d+)?)\s*(tr|trieu|cu)\s*(\d)?\b", RegexOptions.CultureInvariant)]
    private static partial Regex MillionBudgetRegex();

    [GeneratedRegex(@"\b(\d{2,4}(?:[.,]\d+)?)\s*(k|nghin|ngan)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ThousandBudgetRegex();

    [GeneratedRegex(@"\b(\d{2,3}(?:[.,]\d{3})+|\d{5,8})\s*(d|dong|vnd)?\b", RegexOptions.CultureInvariant)]
    private static partial Regex ExactVndRegex();
}
