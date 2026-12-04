using RestaurantFoodManagerSystem.Application.Services.Order;

namespace RestaurantFoodManagerSystem.Application.Services.Ai;

/// <summary>Kiểm tra độc lập một phần mỗi size, không giữ hoặc trừ nguyên liệu.</summary>
public static class MenuRecommendationAvailability
{
    public static bool CanServeOne(IReadOnlyDictionary<int, decimal> recipe,
        IReadOnlyDictionary<int, decimal> stock, Func<int, bool> ingredientAvailable)
    {
        var requirements = OrderRecipeRequirements.ForQuantity(recipe, 1);
        return requirements.Count > 0 && requirements.All(x => x.Value > 0 && ingredientAvailable(x.Key)
            && stock.TryGetValue(x.Key, out var available) && available >= x.Value);
    }
}
