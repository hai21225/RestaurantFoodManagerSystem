using Microsoft.EntityFrameworkCore;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;

public sealed class MenuService
{
    private readonly AppDbContext _db;
    public MenuService(AppDbContext db)
    {
        _db = db;
    }

    private static string SearchName(string value)
    {
        var normalized = value.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var letters = normalized.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray();
        return System.Text.RegularExpressions.Regex.Replace(new string(letters).Replace('đ', 'd'), "[^a-z0-9]+", " ").Trim();
    }

    public async Task<object> GetPageAsync(int page, int pageSize, int? categoryId, int? foodId, string? search, CancellationToken ct)
    {
        var skip = Paging.ResolveSkip(page, pageSize);
        var categories = await _db.Categories.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.DisplayOrder).ThenBy(c => c.CategoryName).ToListAsync(ct);
        var query = _db.Foods.AsNoTracking().Where(f => f.IsActive && f.IsAvailable && _db.Categories.Any(c => c.CategoryId == f.CategoryId && c.IsActive)
            && _db.FoodSizes.Any(s => s.FoodId == f.FoodId && s.IsActive && _db.Recipes.Any(r => r.SizeId == s.SizeId && r.IsActive)));
        var counts = await query.GroupBy(f => f.CategoryId).Select(g => new { id = g.Key, count = g.Count() }).ToDictionaryAsync(x => x.id, x => x.count, ct);
        if (categoryId.HasValue) query = query.Where(f => f.CategoryId == categoryId);
        if (foodId.HasValue) query = query.Where(f => f.FoodId == foodId);
        var term = SearchName(search ?? "");
        if (term.Length > 0)
        {
            // shortcut: abbreviation search reads names/IDs only; use an indexed search column if this projection becomes a measured bottleneck.
            var names = await query.Select(f => new { f.FoodId, f.FoodName }).ToListAsync(ct);
            var terms = term.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var ids = names.Where(f => {
                var name = SearchName(f.FoodName);
                var initials = string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word => word[0]));
                return terms.All(name.Contains) || (terms.Length == 1 && term.Length >= 2 && initials.StartsWith(term, StringComparison.Ordinal));
            }).Select(f => f.FoodId).ToList();
            query = query.Where(f => ids.Contains(f.FoodId));
        }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(f => f.CategoryId).ThenBy(f => f.FoodName).ThenBy(f => f.FoodId).Skip(skip).Take(pageSize).ToListAsync(ct);
        var foodIds = rows.Select(f => f.FoodId).ToList();
        var sizes = await _db.FoodSizes.AsNoTracking().Where(s => foodIds.Contains(s.FoodId) && s.IsActive && _db.Recipes.Any(r => r.SizeId == s.SizeId && r.IsActive)).ToListAsync(ct);
        var toppings = await (from link in _db.FoodToppings.AsNoTracking() join t in _db.Toppings.AsNoTracking() on link.ToppingId equals t.ToppingId
                              where foodIds.Contains(link.FoodId) && t.IsActive && t.IsAvailable
                              select new { link.FoodId, t.ToppingId, t.ToppingName, t.ToppingPrice, t.IsAvailable, t.StockQuantity }).ToListAsync(ct);
        var groups = categories.Select(c => new { c.CategoryId, c.CategoryName, Foods = rows.Where(f => f.CategoryId == c.CategoryId).Select(f => new {
            f.FoodId, f.FoodName, f.FoodDescription, f.FoodImageUrl, f.FoodPrice,
            Sizes = sizes.Where(s => s.FoodId == f.FoodId).Select(s => new { s.SizeId, s.SizeName, s.SizePrice, s.IsDefault }),
            Toppings = toppings.Where(t => t.FoodId == f.FoodId).Select(t => new { t.ToppingId, t.ToppingName, t.ToppingPrice, t.IsAvailable, t.StockQuantity })
        }) });
        return new { page, pageSize, total, items = groups, categories = categories.Select(c => new { c.CategoryId, c.CategoryName, count = counts.GetValueOrDefault(c.CategoryId) }) };
    }

    public async Task<object> GetMenuAsync(CancellationToken ct = default)
    {
        var categories = await _db.Categories.AsNoTracking().Where(c => c.IsActive)
            .OrderBy(c => c.DisplayOrder).ThenBy(c => c.CategoryName).ToListAsync(ct);
        var foods = await _db.Foods.AsNoTracking().Where(f => f.IsActive && f.IsAvailable).ToListAsync(ct);
        var sizes = await _db.FoodSizes.AsNoTracking()
            .Where(s => s.IsActive && _db.Recipes.Any(r => r.SizeId == s.SizeId && r.IsActive))
            .ToListAsync(ct);
        var sizesByFood = sizes
            .GroupBy(s => s.FoodId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var toppings = await _db.Toppings.AsNoTracking().Where(t => t.IsActive && t.IsAvailable).ToListAsync(ct);


        var toppingLinks = await _db.FoodToppings.AsNoTracking()
            .Select(ft => new { ft.FoodId, ft.ToppingId })
            .ToListAsync(ct);
        var toppingIdsByFood = toppingLinks
            .GroupBy(x => x.FoodId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.ToppingId).ToHashSet());

        return categories.Select(c => new { c.CategoryId, c.CategoryName, c.CategoryDescription,
            Foods = foods.Where(f => f.CategoryId == c.CategoryId && sizesByFood.ContainsKey(f.FoodId)).Select(f => new { f.FoodId, f.FoodName, f.FoodDescription, f.FoodImageUrl, f.FoodPrice,
                Sizes = sizesByFood[f.FoodId].Select(s => new { s.SizeId, s.SizeName, s.SizePrice, s.IsDefault }),
                Toppings = toppings.Where(t =>
                        toppingIdsByFood.TryGetValue(f.FoodId, out var linkedIds) && linkedIds.Contains(t.ToppingId))
                    .Select(t => new { t.ToppingId, t.ToppingName, t.ToppingPrice, t.IsAvailable, t.StockQuantity }) }) });
    }
}
