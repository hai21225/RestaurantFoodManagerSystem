using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RestaurantFoodManagerSystem.Infrastructure.Ai;

namespace RestaurantFoodManagerSystem.Application.Services.Ai;

public static class AiAnalyticsSlices
{
    public const string Revenue = "revenue";
    public const string MenuEngineering = "menu";
    public const string Inventory = "inventory";
    public const string Kitchen = "kitchen";
    public const string TablesPromos = "tables_promos";

    public static readonly string[] All =
    [
        Revenue,
        MenuEngineering,
        Inventory,
        Kitchen,
        TablesPromos
    ];
}

public sealed record ResolvedAdminIntent(
    IReadOnlyList<string> Slices,
    string BucketPeriod,
    string PeriodLabel,
    DateTime FromUtc,
    DateTime ToUtc,
    DateTime PrevFromUtc,
    DateTime PrevToUtc,
    int TopLimit);

/// <summary>
/// Bộ phân tích ý định lai (Hybrid 1-call):
/// Ưu tiên bắt từ khoá tiếng Việt không dấu/có dấu trong C# (&lt;1 ms); chỉ hỏi Qwen phân loại JSON ngắn
/// khi câu hỏi mơ hồ không khớp từ khoá nào.
/// </summary>
public sealed partial class AiIntentParser
{
    private readonly IQwenOpenAiClient _qwenClient;

    public AiIntentParser(IQwenOpenAiClient qwenClient)
    {
        _qwenClient = qwenClient;
    }

    public async Task<ResolvedAdminIntent> ResolveAdminIntentAsync(
        string prompt,
        string? sliceHint,
        string? periodHint,
        CancellationToken ct = default)
    {
        var normalized = NormalizeSearchText(prompt);
        var slices = ResolveSlicesFromKeywords(normalized, sliceHint);
        var (bucketPeriod, label, fromUtc, toUtc, prevFromUtc, prevToUtc) = ResolveTimeRange(normalized, periodHint);
        var topLimit = ExtractTopLimit(normalized);

        if (slices.Count == 0)
        {
            var llmSlices = await TryClassifySlicesViaQwenAsync(prompt, ct);
            slices = llmSlices.Count > 0 ? llmSlices : [.. AiAnalyticsSlices.All];
        }

        return new ResolvedAdminIntent(
            slices,
            bucketPeriod,
            label,
            fromUtc,
            toUtc,
            prevFromUtc,
            prevToUtc,
            topLimit);
    }

    public static List<string> ResolveSlicesFromKeywords(string normalizedPrompt, string? sliceHint)
    {
        var result = new List<string>();

        if (!string.IsNullOrWhiteSpace(sliceHint))
        {
            var hint = sliceHint.Trim().ToLowerInvariant();
            if (hint == "overview" || hint == "all")
            {
                return [.. AiAnalyticsSlices.All];
            }

            if (AiAnalyticsSlices.All.Contains(hint))
            {
                result.Add(hint);
            }
        }

        if (ContainsAny(normalizedPrompt,
                "tong quan", "bao cao chung", "tinh hinh quan", "toan bo", "suc khoe van hanh", "tom tat hom nay"))
        {
            return [.. AiAnalyticsSlices.All];
        }

        if (ContainsAny(normalizedPrompt,
                "doanh thu", "doanh so", "tien thu", "thanh toan", "momo", "tien mat", "chuyen khoan",
                "gio cao diem", "khung gio", "vang khach", "ca thu ngan", "chenh lech ca", "trung binh don", "aov", "xu huong"))
        {
            AddUnique(result, AiAnalyticsSlices.Revenue);
        }

        if (ContainsAny(normalizedPrompt,
                "ban chay", "top mon", "mon e", "loi nhuan", "gia von", "cogs", "bien lai", "bien loi nhuan",
                "menu", "thuc don", "ngoi sao", "bo sua", "cong thuc", "mon nao lai", "mon nao ban"))
        {
            AddUnique(result, AiAnalyticsSlices.MenuEngineering);
        }

        if (ContainsAny(normalizedPrompt,
                "ton kho", "nguyen lieu", "sap het", "het hang", "hu hong", "nhap kho", "tieu hao", "hao hut", "kho hang", "stock"))
        {
            AddUnique(result, AiAnalyticsSlices.Inventory);
        }

        if (ContainsAny(normalizedPrompt,
                "bep", "che bien", "ra mon", "tre mon", "cham", "phieu bep", "huy mon", "huy don", "ly do huy", "kitchen"))
        {
            AddUnique(result, AiAnalyticsSlices.Kitchen);
        }

        if (ContainsAny(normalizedPrompt,
                "dat ban", "no show", "no-show", "khach bung", "ban an", "khu vuc", "tang", "khuyen mai",
                "voucher", "giam gia", "uu dai", "cong suat ban", "lap day"))
        {
            AddUnique(result, AiAnalyticsSlices.TablesPromos);
        }

        return result;
    }

    public static (string BucketPeriod, string Label, DateTime FromUtc, DateTime ToUtc, DateTime PrevFromUtc, DateTime PrevToUtc)
        ResolveTimeRange(string normalizedPrompt, string? periodHint)
    {
        var nowVn = VietnamTime.ToVn(DateTime.UtcNow);
        var todayVn = nowVn.Date;

        var hint = (periodHint ?? string.Empty).Trim().ToLowerInvariant();

        // Ngày cụ thể dd/MM/yyyy hoặc dd/MM trong câu hỏi
        var explicitDate = TryExtractExplicitVnDate(normalizedPrompt, todayVn.Year);
        if (explicitDate.HasValue)
        {
            var start = explicitDate.Value;
            var end = start.AddDays(1);
            return ("day", $"Ngày {start:dd/MM/yyyy}", VietnamTime.ToUtc(start), VietnamTime.ToUtc(end),
                VietnamTime.ToUtc(start.AddDays(-1)), VietnamTime.ToUtc(start));
        }

        if (ContainsAny(normalizedPrompt, "hom qua", "ngay hom qua") || hint == "yesterday")
        {
            var start = todayVn.AddDays(-1);
            var end = todayVn;
            return ("day", $"Hôm qua ({start:dd/MM/yyyy})", VietnamTime.ToUtc(start), VietnamTime.ToUtc(end),
                VietnamTime.ToUtc(start.AddDays(-1)), VietnamTime.ToUtc(start));
        }

        if (ContainsAny(normalizedPrompt, "hom nay", "ngay hom nay", "ca hom nay") ||
            (hint == "day" && !ContainsAny(normalizedPrompt, "tuan", "thang", "7 ngay", "30 ngay")))
        {
            var start = todayVn;
            var end = todayVn.AddDays(1);
            return ("day", $"Hôm nay ({start:dd/MM/yyyy})", VietnamTime.ToUtc(start), VietnamTime.ToUtc(end),
                VietnamTime.ToUtc(start.AddDays(-1)), VietnamTime.ToUtc(start));
        }

        if (ContainsAny(normalizedPrompt, "tuan truoc", "tuan qua") || hint == "last_week")
        {
            var thisMonday = todayVn.AddDays(-(((int)todayVn.DayOfWeek + 6) % 7));
            var start = thisMonday.AddDays(-7);
            var end = thisMonday;
            return ("week", $"Tuần trước ({start:dd/MM} – {end.AddDays(-1):dd/MM})",
                VietnamTime.ToUtc(start), VietnamTime.ToUtc(end),
                VietnamTime.ToUtc(start.AddDays(-7)), VietnamTime.ToUtc(start));
        }

        if (ContainsAny(normalizedPrompt, "7 ngay", "bay ngay") || hint == "7d")
        {
            var start = todayVn.AddDays(-6);
            var end = todayVn.AddDays(1);
            return ("week", $"7 ngày gần nhất ({start:dd/MM} – {todayVn:dd/MM})",
                VietnamTime.ToUtc(start), VietnamTime.ToUtc(end),
                VietnamTime.ToUtc(start.AddDays(-7)), VietnamTime.ToUtc(start));
        }

        if (ContainsAny(normalizedPrompt, "thang truoc") || hint == "last_month")
        {
            var thisMonth = new DateTime(todayVn.Year, todayVn.Month, 1);
            var start = thisMonth.AddMonths(-1);
            var prevStart = start.AddMonths(-1);
            return ("month", $"Tháng trước ({start:MM/yyyy})",
                VietnamTime.ToUtc(start), VietnamTime.ToUtc(thisMonth),
                VietnamTime.ToUtc(prevStart), VietnamTime.ToUtc(start));
        }

        if (ContainsAny(normalizedPrompt, "30 ngay", "ba muoi ngay") || hint == "30d")
        {
            var start = todayVn.AddDays(-29);
            var end = todayVn.AddDays(1);
            return ("month", $"30 ngày gần nhất ({start:dd/MM} – {todayVn:dd/MM})",
                VietnamTime.ToUtc(start), VietnamTime.ToUtc(end),
                VietnamTime.ToUtc(start.AddDays(-30)), VietnamTime.ToUtc(start));
        }

        if (ContainsAny(normalizedPrompt, "thang nay", "trong thang", "ca thang") || hint == "month")
        {
            var start = new DateTime(todayVn.Year, todayVn.Month, 1);
            var end = start.AddMonths(1);
            var prevStart = start.AddMonths(-1);
            return ("month", $"Tháng này ({start:MM/yyyy})",
                VietnamTime.ToUtc(start), VietnamTime.ToUtc(end),
                VietnamTime.ToUtc(prevStart), VietnamTime.ToUtc(start));
        }

        if (ContainsAny(normalizedPrompt, "tuan nay", "trong tuan") || hint == "week")
        {
            var start = todayVn.AddDays(-(((int)todayVn.DayOfWeek + 6) % 7));
            var end = start.AddDays(7);
            return ("week", $"Tuần này ({start:dd/MM} – {end.AddDays(-1):dd/MM})",
                VietnamTime.ToUtc(start), VietnamTime.ToUtc(end),
                VietnamTime.ToUtc(start.AddDays(-7)), VietnamTime.ToUtc(start));
        }

        // Mặc định cho phân tích vận hành quản trị: 7 ngày gần nhất để đủ mẫu xu hướng & tồn kho
        var defaultStart = todayVn.AddDays(-6);
        var defaultEnd = todayVn.AddDays(1);
        return ("week", $"7 ngày gần nhất ({defaultStart:dd/MM} – {todayVn:dd/MM})",
            VietnamTime.ToUtc(defaultStart), VietnamTime.ToUtc(defaultEnd),
            VietnamTime.ToUtc(defaultStart.AddDays(-7)), VietnamTime.ToUtc(defaultStart));
    }

    public static string NormalizeSearchText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var decomposed = input.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            sb.Append(ch switch
            {
                'đ' => 'd',
                'Đ' => 'd',
                _ => ch
            });
        }

        return WhitespaceRegex().Replace(sb.ToString(), " ").Trim();
    }

    private static int ExtractTopLimit(string normalizedPrompt)
    {
        var match = TopLimitRegex().Match(normalizedPrompt);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var n))
        {
            return Math.Clamp(n, 3, 20);
        }

        return 8;
    }

    private static DateTime? TryExtractExplicitVnDate(string normalizedPrompt, int fallbackYear)
    {
        var isoMatch = IsoDateRegex().Match(normalizedPrompt);
        if (isoMatch.Success &&
            DateTime.TryParseExact(isoMatch.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var isoDt))
        {
            return DateTime.SpecifyKind(isoDt.Date, DateTimeKind.Unspecified);
        }

        var vnMatch = VnDateRegex().Match(normalizedPrompt);
        if (vnMatch.Success &&
            int.TryParse(vnMatch.Groups[1].Value, out var day) &&
            int.TryParse(vnMatch.Groups[2].Value, out var month))
        {
            var year = vnMatch.Groups[3].Success && int.TryParse(vnMatch.Groups[3].Value, out var y)
                ? (y < 100 ? 2000 + y : y)
                : fallbackYear;
            if (month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
            {
                return new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified);
            }
        }

        return null;
    }

    private async Task<List<string>> TryClassifySlicesViaQwenAsync(string prompt, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return [];
        }

        var messages = new List<QwenChatMessage>
        {
            new("system",
                "Phân loại câu hỏi quản trị nhà hàng vào mảng dữ liệu cần đọc. Chỉ trả về JSON dạng {\"slices\":[\"revenue\",\"menu\",\"inventory\",\"kitchen\",\"tables_promos\"]}. Chọn 1 đến 3 mảng sát nhất."),
            new("user", prompt.Trim())
        };

        var res = await _qwenClient.ChatAsync(messages, temperature: 0.0, maxTokens: 90, ct);
        if (!res.Success)
        {
            return [];
        }

        var list = new List<string>();
        try
        {
            var json = ExtractFirstJsonObject(res.Content);
            if (!string.IsNullOrEmpty(json))
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("slices", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        var val = el.GetString()?.Trim().ToLowerInvariant();
                        if (val is not null && AiAnalyticsSlices.All.Contains(val))
                        {
                            AddUnique(list, val);
                        }
                    }
                }
            }
        }
        catch
        {
            // Bỏ qua nếu LLM không trả đúng JSON ⇒ mặc định đọc Overview.
        }

        return list;
    }

    public static string? ExtractFirstJsonObject(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        return text[start..(end + 1)];
    }

    private static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (var needle in needles)
        {
            if (haystack.Contains(needle, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddUnique(List<string> list, string value)
    {
        if (!list.Contains(value, StringComparer.Ordinal))
        {
            list.Add(value);
        }
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\btop\s*(\d{1,2})\b", RegexOptions.CultureInvariant)]
    private static partial Regex TopLimitRegex();

    [GeneratedRegex(@"\b(20\d{2}-\d{2}-\d{2})\b", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"\b(\d{1,2})/(\d{1,2})(?:/(\d{2,4}))?\b", RegexOptions.CultureInvariant)]
    private static partial Regex VnDateRegex();
}
