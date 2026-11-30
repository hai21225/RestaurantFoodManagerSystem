namespace RestaurantFoodManagerSystem.Application.Services.Ai;

/// <summary>Giới hạn tổng nguyên liệu của cả combo, thay vì chỉ kiểm tra từng món riêng lẻ.</summary>
public static class MenuStockLimiter
{
    public static Dictionary<int, int> LimitQuantities(IReadOnlyList<(int SizeId, int Quantity)> items,
        IReadOnlyDictionary<int, IReadOnlyDictionary<int, decimal>> requirements,
        IReadOnlyDictionary<int, decimal> stock)
    {
        var remaining = stock.ToDictionary(x => x.Key, x => x.Value);
        var result = new Dictionary<int, int>();
        foreach (var item in items)
        {
            if (!requirements.TryGetValue(item.SizeId, out var recipe) || recipe.Count == 0) continue;
            var quantity = Math.Max(0, item.Quantity);
            foreach (var ingredient in recipe)
            {
                if (ingredient.Value <= 0) { quantity = 0; break; }
                var available = Math.Max(0, remaining.GetValueOrDefault(ingredient.Key));
                quantity = Math.Min(quantity, (int)Math.Min(int.MaxValue, decimal.Floor(available / ingredient.Value)));
            }
            if (quantity == 0) continue;
            result[item.SizeId] = quantity;
            foreach (var ingredient in recipe) remaining[ingredient.Key] -= ingredient.Value * quantity;
        }
        return result;
    }
}
