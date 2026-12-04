using Microsoft.EntityFrameworkCore;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;

public class FoodToppingService
{
    private readonly AppDbContext _db;

    public FoodToppingService(AppDbContext db)
    {
        _db = db;
    }


    public async Task<object> GetPageAsync(int foodId, int page, int pageSize, string? search, CancellationToken ct)
    {
        var skip = Paging.ResolveSkip(page, pageSize);
        if (!await _db.Foods.AnyAsync(x => x.FoodId == foodId, ct)) throw new KeyNotFoundException("Food not found");
        var query = _db.Toppings.AsNoTracking().Where(x => x.IsActive && _db.FoodToppings.Any(link => link.FoodId == foodId && link.ToppingId == x.ToppingId));
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(x => x.ToppingName.Contains(search.Trim()));
        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(x => x.ToppingName).ThenBy(x => x.ToppingId).Skip(skip).Take(pageSize)
            .Select(x => new ToppingResponseDto { ToppingId = x.ToppingId, ToppingName = x.ToppingName, ToppingPrice = x.ToppingPrice,
                IsActive = x.IsActive, IsAvailable = x.IsAvailable, StockQuantity = x.StockQuantity }).ToListAsync(ct);
        return new { items, total, page, pageSize };
    }

    // ============================
    // GET TOPPINGS OF FOOD
    // ============================

    public async Task<List<ToppingResponseDto>>
        GetToppingsByFoodIdAsync(int foodId, CancellationToken ct = default)
    {
        var food = await _db.Foods.FindAsync([foodId], ct);

        if (food == null)
        {
            throw new KeyNotFoundException("Food not found");
        }

        var foodToppings = await _db.FoodToppings
            .AsNoTracking()
            .Where(x => x.FoodId == foodId)
            .ToListAsync(ct);

        if (!foodToppings.Any())
        {
            return new List<ToppingResponseDto>();
        }

        var toppingIds = foodToppings
            .Select(x => x.ToppingId)
            .ToList();

        var toppings = await _db.Toppings
            .AsNoTracking()
            .Where(x =>
                toppingIds.Contains(x.ToppingId) &&
                x.IsActive)
            .ToListAsync(ct);

        return toppings.Select(x => new ToppingResponseDto
        {
            ToppingId = x.ToppingId,
            ToppingName = x.ToppingName,
            ToppingPrice = x.ToppingPrice,
            IsActive = x.IsActive,
            IsAvailable = x.IsAvailable,
            StockQuantity = x.StockQuantity
        }).ToList();
    }


    // ============================
    // ASSIGN
    // ============================

    public async Task<bool> AssignAsync(
        int foodId,
        int toppingId,
        CancellationToken ct = default)
    {
        var food = await _db.Foods.FindAsync([foodId], ct);

        if (food == null)
        {
            throw new KeyNotFoundException("Food not found");
        }

        var topping = await _db.Toppings
            .FindAsync([toppingId], ct);

        if (topping == null || !topping.IsActive)
        {
            throw new KeyNotFoundException("Topping not found");
        }

        var exists = await _db.FoodToppings.AnyAsync(x =>
            x.FoodId == foodId &&
            x.ToppingId == toppingId, ct);

        if (exists)
        {
            throw new InvalidOperationException(
                "Topping already assigned to this food"
            );
        }

        var foodTopping = new FoodTopping
        {
            FoodId = foodId,
            ToppingId = toppingId
        };

        await _db.FoodToppings.AddAsync(foodTopping, ct);

        return await _db.SaveChangesAsync(ct) > 0;
    }


    // ============================
    // REMOVE
    // ============================

    public async Task<bool> RemoveAsync(
        int foodId,
        int toppingId,
        CancellationToken ct = default)
    {
        var foodTopping = await _db.FoodToppings
            .FirstOrDefaultAsync(x =>
                x.FoodId == foodId &&
                x.ToppingId == toppingId, ct);

        if (foodTopping == null)
        {
            return false;
        }

        _db.FoodToppings.Remove(foodTopping);

        return await _db.SaveChangesAsync(ct) > 0;
    }
}
