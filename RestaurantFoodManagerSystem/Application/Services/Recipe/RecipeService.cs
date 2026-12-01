using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;

public sealed class RecipeService
{
    private readonly AppDbContext _db;

    public RecipeService(AppDbContext db) => _db = db;

    public async Task<object> GetCatalogPageAsync(int page, int pageSize, string? search, int? foodId, string state, CancellationToken ct)
    {
        var skip = Paging.ResolveSkip(page, pageSize);
        if (state is not ("all" or "configured" or "missing")) throw new ArgumentException("Bộ lọc công thức không hợp lệ.");
        var query = from size in _db.FoodSizes.AsNoTracking() join food in _db.Foods.AsNoTracking() on size.FoodId equals food.FoodId
                    where size.IsActive || _db.Recipes.Any(r => r.SizeId == size.SizeId)
                    select new { size, food };
        if (foodId.HasValue) query = query.Where(x => x.food.FoodId == foodId);
        if (state != "all") query = query.Where(x => x.size.IsActive && x.food.IsActive && _db.Recipes.Any(r => r.SizeId == x.size.SizeId && r.IsActive) == (state == "configured"));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(x => x.food.FoodName.ToLower().Contains(term) || x.size.SizeName.ToLower().Contains(term)
                || _db.Recipes.Any(r => r.SizeId == x.size.SizeId && (r.Name.ToLower().Contains(term) || r.Version.ToLower().Contains(term))));
        }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(x => x.food.FoodName).ThenBy(x => x.size.SizeId).Skip(skip).Take(pageSize).ToListAsync(ct);
        var ids = rows.Select(x => x.size.SizeId).ToList();
        var recipes = await _db.Recipes.AsNoTracking().Where(r => ids.Contains(r.SizeId)).Select(r => new RecipeSummaryResponse {
            RecipeId = r.RecipeId, SizeId = r.SizeId, Name = r.Name, Version = r.Version, IsActive = r.IsActive,
            IngredientCount = _db.RecipeIngredients.Count(i => i.RecipeId == r.RecipeId)
        }).ToListAsync(ct);
        var foods = await _db.Foods.AsNoTracking().OrderBy(f => f.FoodName).Select(f => new { f.FoodId, f.FoodName, f.IsActive }).ToListAsync(ct);
        var summary = new { active = await _db.Ingredients.CountAsync(i => i.IsActive, ct), inactive = await _db.Ingredients.CountAsync(i => !i.IsActive, ct), recipes = await _db.Recipes.CountAsync(r => r.IsActive, ct) };
        return new { page, pageSize, total, recipes, foods, summary, items = rows.Select(x => new { x.size.SizeId, x.size.SizeName, x.size.SizePrice, x.size.IsDefault, x.size.IsActive, x.food.FoodId, x.food.FoodName, foodIsActive = x.food.IsActive }) };
    }

    /// <summary>
    /// Danh sách công thức (Nhóm C/GĐ7). Mặc định chỉ trả công thức đang hoạt động;
    /// truyền <paramref name="includeInactive"/> = true để quản trị viên xem cả công thức
    /// đã soft-delete và khôi phục.
    /// </summary>
    public Task<List<RecipeSummaryResponse>> GetAllAsync(CancellationToken ct = default) =>
        GetAllAsync(includeInactive: false, ct);

    public Task<List<RecipeSummaryResponse>> GetAllAsync(bool includeInactive, CancellationToken ct) =>
        (from r in _db.Recipes.AsNoTracking()
         where includeInactive || r.IsActive
         select new RecipeSummaryResponse
         {
             RecipeId = r.RecipeId,
             SizeId = r.SizeId,
             Name = r.Name,
             Version = r.Version,
             IsActive = r.IsActive,
             IngredientCount = _db.RecipeIngredients.Count(ri => ri.RecipeId == r.RecipeId)
         }).ToListAsync(ct);

    public async Task<Recipe> CreateAsync(RecipeRequest r, CancellationToken ct)
    {
        await ValidateRecipeRequestAsync(r, excludeRecipeId: null, ct);

        await using var tx = await _db.Database.BeginTransactionAsync(ct);

        var x = new Recipe
        {
            SizeId = r.SizeId,
            Name = (r.Name ?? string.Empty).Trim(),
            Version = string.IsNullOrWhiteSpace(r.Version) ? "1" : r.Version.Trim(),
            IsActive = true
        };
        _db.Recipes.Add(x);

        try
        {
            // Phải lưu recipe trước để có RecipeId cho các dòng nguyên liệu.
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            _db.ChangeTracker.Clear();

            // Unique index lọc (recipes.SizeId WHERE IsActive=1) là chốt chặn cuối khi
            // hai request tạo công thức cho cùng size chạy đồng thời.
            if (await _db.Recipes.AsNoTracking().AnyAsync(x => x.SizeId == r.SizeId && x.IsActive, ct))
                throw new InvalidOperationException("This size already has an active recipe");

            throw;
        }

        foreach (var i in r.Ingredients)
        {
            _db.RecipeIngredients.Add(new RecipeIngredient
            {
                RecipeId = x.RecipeId,
                IngredientId = i.IngredientId,
                Quanlity = i.Quanlity
            });
        }
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return x;
    }

    public async Task<RecipeResponse?> GetDetailsAsync(int id, CancellationToken ct)
    {
        var recipe = await _db.Recipes.AsNoTracking().FirstOrDefaultAsync(x => x.RecipeId == id, ct);
        if (recipe is null) return null;

        var ingredients = await (from ri in _db.RecipeIngredients
                                 join i in _db.Ingredients on ri.IngredientId equals i.IngredientId
                                 where ri.RecipeId == id
                                 select new RecipeIngredientResponse
                                 {
                                     IngredientId = i.IngredientId,
                                     IngredientName = i.Name,
                                     Unit = i.Unit,
                                     Quanlity = ri.Quanlity
                                 }).ToListAsync(ct);

        // Nhóm C/GĐ7: join tên món/cỡ để tiêu đề chi tiết công thức hiển thị đúng.
        var sizeInfo = await (from fs in _db.FoodSizes.AsNoTracking()
                              join f in _db.Foods.AsNoTracking() on fs.FoodId equals f.FoodId
                              where fs.SizeId == recipe.SizeId
                              select new { f.FoodName, fs.SizeName }).FirstOrDefaultAsync(ct);

        return new RecipeResponse
        {
            RecipeId = recipe.RecipeId,
            SizeId = recipe.SizeId,
            Name = recipe.Name,
            Version = recipe.Version,
            IsActive = recipe.IsActive,
            FoodName = sizeInfo?.FoodName ?? string.Empty,
            SizeName = sizeInfo?.SizeName ?? string.Empty,
            Ingredients = ingredients
        };
    }

    public Task<bool> DeleteAsync(int id, CancellationToken ct) =>
        SetActiveAsync(id, false, ct);

    /// <summary>
    /// Khôi phục/tắt công thức bằng soft-delete; định lượng nguyên liệu vẫn được giữ
    /// để lịch sử và báo cáo không bị ảnh hưởng.
    /// </summary>
    public async Task<bool> SetActiveAsync(int id, bool active, CancellationToken ct = default)
    {
        var x = await _db.Recipes.FindAsync([id], ct);
        if (x is null) return false;

        if (active &&
            await _db.Recipes.AnyAsync(r =>
                r.SizeId == x.SizeId &&
                r.RecipeId != id &&
                r.IsActive, ct))
        {
            throw new InvalidOperationException("This size already has an active recipe");
        }

        x.IsActive = active;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> UpdateAsync(int id, RecipeRequest r, CancellationToken ct)
    {
        var recipe = await _db.Recipes.FirstOrDefaultAsync(x => x.RecipeId == id, ct);
        if (recipe is null)
        {
            return false;
        }

        // C-19: chỉ sửa được bản đang chạy. Bản đã bị thay thế thì phải sửa bản mới nhất.
        if (!recipe.IsActive)
        {
            throw new InvalidOperationException(
                "This recipe version is no longer active; update the current version instead");
        }

        await ValidateRecipeRequestAsync(r, excludeRecipeId: id, ct);

        // Serializable: đọc–ghi–ghi phải nguyên tử, nếu không sẽ có lúc size không còn
        // công thức đang chạy (⇒ trừ kho sai) hoặc hai bản cùng active.
        await using var tx = await _db.Database.BeginTransactionAsync(ct);

        // Bước 1: chuyển bản cũ sang không hoạt động. SaveChanges riêng để lệnh UPDATE
        // chạy TRƯỚC lệnh INSERT của bản mới — unique index (SizeId) WHERE IsActive=1
        // sẽ chặn INSERT nếu bản cũ chưa được chuyển sang inactive.
        recipe.IsActive = false;
        await _db.SaveChangesAsync(ct);

        // Bước 2: tạo bản mới.
        var version = ResolveVersion(r.Version, recipe.Version);
        var created = new Recipe
        {
            SizeId = r.SizeId,
            Name = (r.Name ?? string.Empty).Trim(),
            Version = version,
            IsActive = true
        };
        _db.Recipes.Add(created);
        await _db.SaveChangesAsync(ct);

        foreach (var i in r.Ingredients)
        {
            _db.RecipeIngredients.Add(new RecipeIngredient
            {
                RecipeId = created.RecipeId,
                IngredientId = i.IngredientId,
                Quanlity = i.Quanlity
            });
        }
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// C-19: chốt phiên bản của bản công thức mới.
    /// Client gửi version rỗng hoặc **đúng bằng** version đang chạy ⇒ server tự tăng
    /// (1 → 2) để không có hai bản cùng tên phiên bản. Ngược lại giữ nguyên version client gửi.
    /// </summary>
    private async Task ValidateRecipeRequestAsync(RecipeRequest r, int? excludeRecipeId, CancellationToken ct)
    {
        if (!await _db.FoodSizes.AnyAsync(x => x.SizeId == r.SizeId && x.IsActive, ct))
            throw new KeyNotFoundException("Food size not found");
        if (r.Ingredients is null || r.Ingredients.Count == 0)
            throw new ArgumentException("Recipe must contain at least one ingredient");

        var ids = r.Ingredients.Select(i => i.IngredientId).ToList();
        if (ids.Count != ids.Distinct().Count())
            throw new ArgumentException("An ingredient cannot be repeated in the same recipe");

        if (r.Ingredients.Any(i => i.Quanlity <= 0))
            throw new ArgumentException("Ingredient quantity must be greater than zero");

        var valid = await _db.Ingredients.CountAsync(i => ids.Contains(i.IngredientId) && i.IsActive, ct);
        if (valid != ids.Count) throw new KeyNotFoundException("One or more ingredients not found");

        if (await _db.Recipes.AnyAsync(
                x => x.SizeId == r.SizeId
                  && x.IsActive
                  && (!excludeRecipeId.HasValue || x.RecipeId != excludeRecipeId.Value), ct))
        {
            throw new InvalidOperationException("This size already has an active recipe");
        }
    }

    private static string ResolveVersion(string? requested, string currentVersion)
    {
        var trimmed = (requested ?? string.Empty).Trim();

        if (trimmed.Length == 0
            || string.Equals(trimmed, currentVersion, StringComparison.OrdinalIgnoreCase))
        {
            return NextVersion(currentVersion);
        }

        return trimmed;
    }

    /// <summary>Phiên bản kế tiếp: "1" → "2"; "1.5" → "1.5-2" (giới hạn 50 ký tự của cột).</summary>
    private static string NextVersion(string currentVersion)
    {
        var trimmed = (currentVersion ?? string.Empty).Trim();

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            return (number + 1).ToString(CultureInfo.InvariantCulture);
        }

        return trimmed.Length >= 48 ? trimmed : trimmed + "-2";
    }
}
