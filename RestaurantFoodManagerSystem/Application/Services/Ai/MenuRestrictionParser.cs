using System.Text.RegularExpressions;

namespace RestaurantFoodManagerSystem.Application.Services.Ai;

/// <summary>Đọc thành phần kiêng từ câu tự nhiên; danh sách chọn nhanh không phải whitelist.</summary>
public static class MenuRestrictionParser
{
    public static string NormalizeEatingPhrases(string prompt) => Regex.Replace(prompt,
        @"\bkhong(?: the)? (an|uong|dung)(?: duoc)?\b", "khong $1");

    public static List<string> ExtractExclusions(string normalizedPrompt)
    {
        var result = new List<string>();
        var prompt = NormalizeEatingPhrases(normalizedPrompt);
        foreach (Match match in Regex.Matches(prompt,
            @"\b(?:di ung(?: voi)?|kieng(?: an)?|khong (?:an|uong|dung)|khong dung nap(?: duoc)?)\s+([^.;!?]+)"))
        {
            foreach (var part in Regex.Split(match.Groups[1].Value, @"\s+va\s+|\s*&\s*|[,/]"))
            {
                var text = Regex.Split(part.Trim(),
                    @"\s+(?:nhung|nhe|nha|giup|duoc khong|ngan sach|khoang|uu tien|goi y|tu van|(?:toi|minh) (?:thich|muon|co|can)|cho \d+)\b")[0].Trim();
                if (Regex.IsMatch(text, @"^(khem|nhu cu|nhu truoc|hien tai|truoc do|ngan sach|khoang|thich|uu tien|goi y|tu van|(?:toi|minh) (?:thich|muon|co|can)|\d)\b")) continue;
                text = Regex.Replace(text, @"^(?:(?:cac|nhung) )?(?:mon|loai)(?: an)?(?: co| chua)?\s+", "");
                text = NormalizeIngredient(text);
                if (!string.IsNullOrWhiteSpace(text) && !result.Contains(text, StringComparer.Ordinal)) result.Add(text);
            }
        }
        return result;
    }

    public static string NormalizeIngredient(string text)
    {
        var value = AiIntentParser.NormalizeSearchText(text);
        value = Regex.Replace(value, @"^thit\s+", "");
        return value switch { "pho mai" or "cheese" => "sua", "lac" => "dau phong", _ => value };
    }
}
