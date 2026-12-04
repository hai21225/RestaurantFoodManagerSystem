using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;

public class ToppingService
{
    private readonly AppDbContext _db;
    private readonly IHubContext<RestaurantHub>? _hub;

    public async Task<object> GetPageAsync(int page, int pageSize, string? search, bool? active, CancellationToken ct)
    {
        var skip = Paging.ResolveSkip(page, pageSize);
        var query = _db.Toppings.AsNoTracking();
        if (active.HasValue) query = query.Where(x => x.IsActive == active.Value);
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(x => x.ToppingName.Contains(search.Trim()));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(x => x.ToppingName).ThenBy(x => x.ToppingId).Skip(skip).Take(pageSize).ToListAsync(ct);
        return new { items = rows.Select(x => MapToDto(x)), total, page, pageSize };
    }

    public ToppingService(AppDbContext db, IHubContext<RestaurantHub>? hub = null)
    {
        _db = db;
        _hub = hub;
    }


    public async Task<List<ToppingResponseDto>> GetAllAsync(
        bool includeInactive = false,
        CancellationToken ct = default)
    {
        List<Topping> toppings;

        if (includeInactive)
        {
            toppings = await _db.Toppings
                .AsNoTracking()
                .ToListAsync(ct);
        }
        else
        {
            toppings = await _db.Toppings
                .AsNoTracking()
                .Where(x => x.IsActive)
                .ToListAsync(ct);
        }

        return toppings
            .Select(MapToDto)
            .ToList();
    }


    public async Task<ToppingResponseDto?> GetByIdAsync(int id, CancellationToken ct = default)
    {
        var topping = await _db.Toppings.FindAsync([id], ct);

        if (topping == null)
        {
            return null;
        }

        return MapToDto(topping);
    }


    public async Task<ToppingResponseDto> CreateAsync(
        CreateToppingRequest request,
        CancellationToken ct = default)
    {
        var name = request.ToppingName.Trim();

        var exists = await _db.Toppings.AnyAsync(x =>
            x.ToppingName == name &&
            x.IsActive, ct);

        if (exists)
        {
            throw new InvalidOperationException("Topping already exists");
        }

        ValidateStockQuantity(request.StockQuantity);

        var topping = new Topping
        {
            ToppingName = name,
            ToppingPrice = request.ToppingPrice,
            IsAvailable = request.IsAvailable,
            IsActive = true,
            StockQuantity = request.StockQuantity
        };

        await _db.Toppings.AddAsync(topping, ct);

        var result = await _db.SaveChangesAsync(ct);

        if (result <= 0)
        {
            throw new InvalidOperationException("Failed to create topping");
        }

        await BroadcastToppingUpdatedAsync(topping, ct);
        return MapToDto(topping);
    }


    public async Task<ToppingResponseDto?> UpdateAsync(
        int id,
        UpdateToppingRequest request,
        CancellationToken ct = default)
    {
        var topping = await _db.Toppings.FindAsync([id], ct);

        if (topping == null)
        {
            return null;
        }

        var name = request.ToppingName.Trim();

        var duplicate = await _db.Toppings.AnyAsync(x =>
            x.ToppingId != id &&
            x.ToppingName == name &&
            x.IsActive, ct);

        if (duplicate)
        {
            throw new InvalidOperationException("Topping name already exists");
        }

        ValidateStockQuantity(request.StockQuantity);

        topping.ToppingName = name;
        topping.ToppingPrice = request.ToppingPrice;
        topping.IsAvailable = request.IsAvailable;
        topping.StockQuantity = request.StockQuantity;

        await _db.SaveChangesAsync(ct);
        await BroadcastToppingUpdatedAsync(topping, ct);

        return MapToDto(topping);
    }


    public async Task<bool> UpdateAvailabilityAsync(
        int id,
        bool isAvailable,
        CancellationToken ct = default)
    {
        var topping = await _db.Toppings.FindAsync([id], ct);

        if (topping == null)
        {
            return false;
        }

        if (isAvailable && !topping.IsActive)
        {
            throw new InvalidOperationException("Cannot make an inactive topping available");
        }

        topping.IsAvailable = isAvailable;

        var saved = await _db.SaveChangesAsync(ct) > 0;
        if (saved)
        {
            await BroadcastToppingUpdatedAsync(topping, ct);
        }

        return saved;
    }


    public Task<bool> DeleteAsync(int id, CancellationToken ct = default) =>
        SetActiveAsync(id, false, ct);


    /// <summary>
    /// Bật/tắt vòng đời topping (soft-delete/restore). Khi tắt, topping cũng không còn
    /// khả dụng để chọn trong POS; dữ liệu lịch sử vẫn được giữ.
    /// </summary>
    public async Task<bool> SetActiveAsync(
        int id,
        bool active,
        CancellationToken ct = default)
    {
        var topping = await _db.Toppings.FindAsync([id], ct);

        if (topping == null)
        {
            return false;
        }

        if (active &&
            await _db.Toppings.AnyAsync(x =>
                x.ToppingId != id &&
                x.ToppingName == topping.ToppingName &&
                x.IsActive, ct))
        {
            throw new InvalidOperationException("Topping name already exists");
        }

        topping.IsActive = active;
        if (!active)
        {
            topping.IsAvailable = false;
        }

        await _db.SaveChangesAsync(ct);
        await BroadcastToppingUpdatedAsync(topping, ct);
        return true;
    }


    private static void ValidateStockQuantity(int? stockQuantity)
    {
        if (stockQuantity < 0)
        {
            throw new ArgumentException("StockQuantity must be greater than or equal to 0");
        }
    }

    private async Task BroadcastToppingUpdatedAsync(Topping topping, CancellationToken ct)
    {
        if (_hub is null) return;

        try
        {
            await _hub.Clients.All.SendAsync("ToppingUpdated", MapToDto(topping), ct);
        }
        catch
        {
            // SignalR broadcast failure should not fail topping mutations.
        }
    }

    private static ToppingResponseDto MapToDto(Topping topping)
    {
        return new ToppingResponseDto
        {
            ToppingId = topping.ToppingId,
            ToppingName = topping.ToppingName,
            ToppingPrice = topping.ToppingPrice,
            IsActive = topping.IsActive,
            IsAvailable = topping.IsAvailable,
            StockQuantity = topping.StockQuantity
        };
    }
}
