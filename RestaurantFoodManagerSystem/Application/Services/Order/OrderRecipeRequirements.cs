using Microsoft.EntityFrameworkCore;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;

namespace RestaurantFoodManagerSystem.Application.Services.Order;

public static class OrderRecipeRequirements
{
    public static async Task<Dictionary<int, Dictionary<int, decimal>>> LoadAsync(
        AppDbContext db, List<int> sizeIds, CancellationToken ct = default)
    {
        var rows = await (from recipe in db.Recipes.AsNoTracking()
                          join line in db.RecipeIngredients.AsNoTracking() on recipe.RecipeId equals line.RecipeId
                          where recipe.IsActive && sizeIds.Contains(recipe.SizeId)
                          select new { recipe.SizeId, line.IngredientId, line.Quanlity }).ToListAsync(ct);
        return rows.GroupBy(x => x.SizeId).ToDictionary(g => g.Key,
            g => g.GroupBy(x => x.IngredientId).ToDictionary(x => x.Key, x => x.Sum(line => line.Quanlity)));
    }

    public static Dictionary<int, decimal> ForQuantity(IReadOnlyDictionary<int, decimal> recipe, int quantity) =>
        recipe.ToDictionary(x => x.Key, x => x.Value * quantity);
}
