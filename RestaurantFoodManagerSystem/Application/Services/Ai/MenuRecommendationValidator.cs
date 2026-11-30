using System.Text.Json;

namespace RestaurantFoodManagerSystem.Application.Services.Ai;

public static class MenuRecommendationValidator
{
    public sealed record Selection(int SizeId, string Reason);

    public static List<Selection>? Parse(string payload, IReadOnlySet<int> catalog)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1
                || !root.TryGetProperty("recommendations", out var items) || items.ValueKind != JsonValueKind.Array) return null;
            var seen = new HashSet<int>();
            var result = new List<Selection>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Count() != 2
                    || !item.TryGetProperty("sizeId", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var sizeId)
                    || !item.TryGetProperty("reason", out var reason) || reason.ValueKind != JsonValueKind.String) return null;
                var text = reason.GetString()?.Trim();
                if (!catalog.Contains(sizeId) || !seen.Add(sizeId)) continue;
                if (string.IsNullOrWhiteSpace(text) || text.Length > 1000) return null;
                result.Add(new(sizeId, text));
            }
            return result;
        }
        catch (JsonException) { return null; }
    }
}
