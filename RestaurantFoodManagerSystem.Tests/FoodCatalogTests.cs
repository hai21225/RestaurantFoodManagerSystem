using Microsoft.EntityFrameworkCore;
using Xunit;

namespace RestaurantFoodManagerSystem.Tests;

/// <summary>Pins the repository-based services (Food, Category, FoodSize, Topping, FoodTopping).</summary>
public sealed class FoodCatalogTests : TestBase
{
    [Fact]
    public async Task FoodPage_FiltersBeforePaging_AndKeepsLegacyList()
    {
        var category = SeedCategory();
        for (var i = 0; i < 25; i++) SeedFood(category.CategoryId);
        SeedFood(category.CategoryId, isActive: false);
        var first = await Foods.GetPageAsync(1, 20, null, category.CategoryId, "active");
        var second = await Foods.GetPageAsync(2, 20, null, category.CategoryId, "active");
        Assert.Equal(25, first.Total);
        Assert.Equal(20, first.Items.Count);
        Assert.Equal(5, second.Items.Count);
        Assert.Empty(first.Items.Select(x => x.FoodId).Intersect(second.Items.Select(x => x.FoodId)));
        var found = await Foods.GetPageAsync(1, 20, $"FD-{second.Items[0].FoodId:D3}", null, "active");
        Assert.Equal(second.Items[0].FoodId, Assert.Single(found.Items).FoodId);
        Assert.Equal(26, (await Foods.GetAllFoodsAsync(true)).Count);
    }

    [Theory]
    [InlineData(0, 20, "active")]
    [InlineData(1, 101, "active")]
    [InlineData(1, 20, "unknown")]
    public async Task FoodPage_RejectsInvalidQuery(int page, int pageSize, string status)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Foods.GetPageAsync(page, pageSize, null, null, status));
    }

    // ============================ FOOD ============================

    [Fact]
    public async Task AddFood_CreatesActiveFood_AndReturnsDto()
    {
        var category = SeedCategory();

        var dto = await Foods.AddFoodAsync(new CreateFoodRequest
        {
            CategoryId = category.CategoryId,
            FoodName = "  Pho  ",
            FoodDescription = "  beef  ",
            FoodImageUrl = "pho.png",
            FoodPrice = 45m,
            IsAvailable = true
        });

        Assert.Equal("Pho", dto.FoodName);
        Assert.Equal("beef", dto.FoodDescription);
        Assert.Equal(45m, dto.FoodPrice);
        Assert.True(dto.IsActive);
        Assert.True(dto.IsAvailable);

        var stored = Db.Foods.Single(x => x.FoodId == dto.FoodId);
        Assert.True(stored.IsActive);
        Assert.True(stored.CreatedAt > DateTime.UtcNow.AddMinutes(-5));
    }

    [Fact]
    public async Task AddFood_Throws_WhenCategoryDoesNotExist()
    {
        var ex = await Assert.ThrowsAsync<KeyNotFoundException>(() => Foods.AddFoodAsync(new CreateFoodRequest
        {
            CategoryId = 999999,
            FoodName = "Ghost"
        }));

        Assert.Equal("Category not found", ex.Message);
    }

    [Fact]
    public async Task GetFoodById_ReturnsNull_WhenMissing()
    {
        Assert.Null(await Foods.GetFoodByIdAsync(999999));
    }

    [Fact]
    public async Task GetAllFoods_ExcludesInactive_UnlessRequested()
    {
        var category = SeedCategory();
        var active = SeedFood(category.CategoryId);
        var inactive = SeedFood(category.CategoryId, isActive: false);

        var visible = await Foods.GetAllFoodsAsync(includeInactive: false);
        var all = await Foods.GetAllFoodsAsync(includeInactive: true);

        Assert.Contains(visible, x => x.FoodId == active.FoodId);
        Assert.DoesNotContain(visible, x => x.FoodId == inactive.FoodId);
        Assert.Contains(all, x => x.FoodId == inactive.FoodId);
    }

    [Fact]
    public async Task GetFoodsByCategory_ReturnsOnlyActiveFoodsOfThatCategory()
    {
        var first = SeedCategory();
        var second = SeedCategory();
        var expected = SeedFood(first.CategoryId);
        SeedFood(first.CategoryId, isActive: false);
        SeedFood(second.CategoryId);

        var result = await Foods.GetFoodsByCategoryIdAsync(first.CategoryId);

        Assert.Single(result);
        Assert.Equal(expected.FoodId, result[0].FoodId);
    }

    [Fact]
    public async Task GetFoodsByCategory_IncludesInactive_WhenRequested()
    {
        var category = SeedCategory();
        var active = SeedFood(category.CategoryId);
        var inactive = SeedFood(category.CategoryId, isActive: false);

        var visible = await Foods.GetFoodsByCategoryIdAsync(category.CategoryId);
        var all = await Foods.GetFoodsByCategoryIdAsync(
            category.CategoryId,
            includeInactive: true);

        Assert.Contains(visible, x => x.FoodId == active.FoodId);
        Assert.DoesNotContain(visible, x => x.FoodId == inactive.FoodId);
        Assert.Contains(all, x => x.FoodId == inactive.FoodId);
    }

    [Fact]
    public async Task UpdateFood_ReturnsNull_WhenMissing_AndThrowsWhenCategoryMissing()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);

        Assert.Null(await Foods.UpdateFoodAsync(999999, new UpdateFoodRequest { CategoryId = category.CategoryId, FoodName = "x" }));

        await Assert.ThrowsAsync<KeyNotFoundException>(() => Foods.UpdateFoodAsync(food.FoodId, new UpdateFoodRequest
        {
            CategoryId = 999999,
            FoodName = "x"
        }));
    }

    [Fact]
    public async Task UpdateFood_UpdatesEditableFields()
    {
        var category = SeedCategory();
        var other = SeedCategory();
        var food = SeedFood(category.CategoryId);

        var dto = await Foods.UpdateFoodAsync(food.FoodId, new UpdateFoodRequest
        {
            CategoryId = other.CategoryId,
            FoodName = " Updated ",
            FoodDescription = " d ",
            FoodImageUrl = " img ",
            FoodPrice = 99m,
            IsAvailable = false
        });

        Assert.NotNull(dto);
        Assert.Equal(other.CategoryId, dto!.CategoryId);
        Assert.Equal("Updated", dto.FoodName);
        Assert.Equal(99m, dto.FoodPrice);
        Assert.False(dto.IsAvailable);
    }

    [Fact]
    public async Task UpdateAvailability_TogglesFlag_AndReturnsFalseWhenMissing()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId, isAvailable: true);

        Assert.True(await Foods.UpdateAvailabilityAsync(food.FoodId, false));
        Assert.False(Db.Foods.Single(x => x.FoodId == food.FoodId).IsAvailable);
        Assert.False(await Foods.UpdateAvailabilityAsync(999999, true));
    }

    [Fact]
    public async Task DeleteFood_SoftDeletes_AndMakesItUnavailable()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId, isAvailable: true);

        Assert.True(await Foods.DeleteFoodAsync(food.FoodId));

        var stored = Db.Foods.Single(x => x.FoodId == food.FoodId);
        Assert.False(stored.IsActive);
        Assert.False(stored.IsAvailable);
        Assert.False(await Foods.DeleteFoodAsync(999999));
    }

    // ============================ CATEGORY ============================

    [Fact]
    public async Task Category_Crud_RoundTrip()
    {
        Assert.True(await Categories.CreateCategoryAsync(new CategoryDTO
        {
            Name = "Drinks",
            Description = "beverages",
            DisplayOrder = 0
        }));

        var all = await Categories.GetAllCategoriesAsync();
        var created = Assert.Single(all);
        Assert.Equal("Drinks", created.Name);
        Assert.True(created.IsActive);

        Assert.Equal("Drinks", (await Categories.GetCategoryByIdAsync(created.Id)).Name);
        Assert.Single(await Categories.GetCategoriesByNameAsync("rin"));
        Assert.Empty(await Categories.GetCategoriesByNameAsync("nothing"));

        Assert.True(await Categories.UpdateCategoryAsync(new CategoryDTO
        {
            Id = created.Id,
            Name = "Cold Drinks",
            Description = "d",
            DisplayOrder = 2,
            IsActive = false
        }));
        Assert.False((await Categories.GetCategoryByIdAsync(created.Id)).IsActive);

        Assert.True(await Categories.DeleteCategoryAsync(created.Id));
        Assert.False((await Categories.GetCategoryByIdAsync(created.Id)).IsActive);
    }

    [Fact]
    public async Task Category_Throws_WhenEntityIsMissing()
    {
        var ex = await Assert.ThrowsAsync<KeyNotFoundException>(() => Categories.GetCategoryByIdAsync(999999));
        Assert.Equal("Category not found", ex.Message);

        await Assert.ThrowsAsync<ArgumentNullException>(() => Categories.CreateCategoryAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => Categories.UpdateCategoryAsync(null!));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Categories.DeleteCategoryAsync(999999));
    }

    [Fact]
    public async Task Category_TrimsAndRejectsBlankOrDuplicateActiveName()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Categories.CreateCategoryAsync(new CategoryDTO { Name = "   " }));

        Assert.True(await Categories.CreateCategoryAsync(new CategoryDTO
        {
            Name = "  Drinks  ",
            Description = "  cold  "
        }));

        var created = Assert.Single(await Categories.GetAllCategoriesAsync());
        Assert.Equal("Drinks", created.Name);
        Assert.Equal("cold", created.Description);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Categories.CreateCategoryAsync(new CategoryDTO
        {
            Name = "Drinks"
        }));

        Assert.True(await Categories.CreateCategoryAsync(new CategoryDTO { Name = "Snacks" }));
        var second = (await Categories.GetAllCategoriesAsync()).Single(x => x.Name == "Snacks");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Categories.UpdateCategoryAsync(new CategoryDTO
        {
            Id = second.Id,
            Name = "  Drinks ",
            IsActive = true
        }));

        Assert.True(await Categories.DeleteCategoryAsync(second.Id));
        var rawSecond = Db.Categories.Single(x => x.CategoryId == second.Id);
        rawSecond.CategoryName = "Drinks";
        Db.SaveChanges();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Categories.SetActiveAsync(second.Id, true));
    }

    // ============================ FOOD SIZE ============================

    [Fact]
    public async Task FoodSize_Create_Throws_WhenFoodMissing()
    {
        var ex = await Assert.ThrowsAsync<KeyNotFoundException>(() => FoodSizes.CreateAsync(999999, new CreateFoodSizeRequest { SizeName = "M", SizePrice = 10m }));
        Assert.Equal("Food not found", ex.Message);
    }

    [Fact]
    public async Task FoodSize_Create_RejectsDuplicateNameForSameFood()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);
        SeedSize(food.FoodId, 10m, name: "M");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => FoodSizes.CreateAsync(food.FoodId, new CreateFoodSizeRequest { SizeName = "M", SizePrice = 12m }));
        Assert.Equal("This size already exists for this food", ex.Message);
    }

    [Fact]
    public async Task FoodSize_Create_WithDefault_RemovesPreviousDefault()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);
        var originalDefault = SeedSize(food.FoodId, 10m, isDefault: true, name: "M");

        // Simulate a fresh request scope: the service loads its own tracked entity.
        Db.ChangeTracker.Clear();

        var created = await FoodSizes.CreateAsync(food.FoodId, new CreateFoodSizeRequest
        {
            SizeName = "L",
            SizePrice = 15m,
            IsDefault = true
        });

        Assert.True(created.IsDefault);
        Assert.False(Db.FoodSizes.Single(x => x.SizeId == originalDefault.SizeId).IsDefault);
    }

    [Fact]
    public async Task FoodSize_GetByFoodId_ThrowsWhenFoodMissing_AndSkipsInactive()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);
        SeedSize(food.FoodId, 10m, name: "M");
        var inactive = SeedSize(food.FoodId, 11m, name: "X");
        inactive.IsActive = false;
        Db.SaveChanges();

        var ex = await Assert.ThrowsAsync<KeyNotFoundException>(() => FoodSizes.GetByFoodIdAsync(999999));
        Assert.Equal("Food not found", ex.Message);

        var sizes = await FoodSizes.GetByFoodIdAsync(food.FoodId);
        Assert.Single(sizes);
        Assert.Equal("M", sizes[0].SizeName);

        var all = await FoodSizes.GetByFoodIdAsync(
            food.FoodId,
            includeInactive: true);
        Assert.Equal(2, all.Count);
        Assert.Contains(all, x => x.SizeId == inactive.SizeId);
    }

    [Fact]
    public async Task FoodSize_Delete_IsSoft_AndCanBeRestored()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);
        var size = SeedSize(food.FoodId, 10m);

        Assert.True(await FoodSizes.DeleteAsync(food.FoodId, size.SizeId));

        Assert.DoesNotContain(
            await FoodSizes.GetByFoodIdAsync(food.FoodId),
            x => x.SizeId == size.SizeId);
        Assert.Contains(
            await FoodSizes.GetByFoodIdAsync(food.FoodId, includeInactive: true),
            x => x.SizeId == size.SizeId);
        Assert.Null(await FoodSizes.GetByIdAsync(food.FoodId, size.SizeId));
        Assert.NotNull(await FoodSizes.GetByIdAsync(
            food.FoodId,
            size.SizeId,
            includeInactive: true));

        Assert.True(await FoodSizes.SetActiveAsync(food.FoodId, size.SizeId, true));
        Assert.Contains(
            await FoodSizes.GetByFoodIdAsync(food.FoodId),
            x => x.SizeId == size.SizeId);
    }

    [Fact]
    public async Task FoodSize_Restore_Conflicts_WhenActiveNameAlreadyExists()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);
        SeedSize(food.FoodId, 10m, name: "M");

        var deleted = SeedSize(food.FoodId, 11m, name: "L");
        deleted.SizeName = "M";
        deleted.IsActive = false;
        Db.SaveChanges();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => FoodSizes.SetActiveAsync(food.FoodId, deleted.SizeId, true));
    }

    [Fact]
    public async Task FoodSize_GetById_ReturnsNull_WhenFoodDoesNotMatch()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);
        var otherFood = SeedFood(category.CategoryId);
        var size = SeedSize(food.FoodId, 10m);

        Assert.NotNull(await FoodSizes.GetByIdAsync(food.FoodId, size.SizeId));
        Assert.Null(await FoodSizes.GetByIdAsync(otherFood.FoodId, size.SizeId));
        Assert.Null(await FoodSizes.GetByIdAsync(food.FoodId, 999999));
    }

    [Fact]
    public async Task FoodSize_Update_RejectsDuplicate_AndReturnsNullWhenMissing()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);
        SeedSize(food.FoodId, 10m, name: "M");
        var large = SeedSize(food.FoodId, 15m, name: "L");

        Assert.Null(await FoodSizes.UpdateAsync(food.FoodId, 999999, new UpdateFoodSizeRequest { SizeName = "X", SizePrice = 1m }));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => FoodSizes.UpdateAsync(food.FoodId, large.SizeId, new UpdateFoodSizeRequest
        {
            SizeName = "M",
            SizePrice = 15m
        }));
        Assert.Equal("This size already exists for this food", ex.Message);
    }

    [Fact]
    public async Task FoodSize_Update_DoesNotOverwriteFieldsNotChangedByRequest()
    {
        // Defect #31: bản cũ dùng AsNoTracking + Update() nên ghi đè cả các cột không đổi.
        // Mô phỏng một request khác sửa CreatedAt ngay trước khi SaveChanges của request này.
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);
        var size = SeedSize(food.FoodId, 10m, name: "M");
        size.CreatedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Db.SaveChanges();
        Db.ChangeTracker.Clear();

        var concurrentCreatedAt = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var applied = false;
        Db.SavingChanges += (_, _) =>
        {
            if (applied)
            {
                return;
            }

            applied = true;
            Db.Database.ExecuteSqlRaw(
                "UPDATE food_sizes SET CreatedAt = {0} WHERE SizeId = {1}",
                concurrentCreatedAt,
                size.SizeId);
        };

        var updated = await FoodSizes.UpdateAsync(food.FoodId, size.SizeId, new UpdateFoodSizeRequest
        {
            SizeName = "M2",
            SizePrice = 12m,
            IsDefault = false
        });

        Assert.NotNull(updated);
        Assert.Equal("M2", updated!.SizeName);

        using var check = NewContext();
        var reloaded = check.FoodSizes.AsNoTracking().Single(x => x.SizeId == size.SizeId);
        Assert.Equal("M2", reloaded.SizeName);
        Assert.Equal(concurrentCreatedAt, reloaded.CreatedAt);
    }

    [Fact]
    public async Task FoodSize_SetDefault_And_Delete_BehaveAsExpected()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);
        var small = SeedSize(food.FoodId, 10m, isDefault: true, name: "S");
        var large = SeedSize(food.FoodId, 20m, isDefault: false, name: "L");

        // Each act runs against a fresh tracker, mirroring one request scope per operation.
        Db.ChangeTracker.Clear();

        Assert.True(await FoodSizes.SetDefaultAsync(food.FoodId, large.SizeId));
        using (var checkAfterDefault = NewContext())
        {
            Assert.True(checkAfterDefault.FoodSizes.Single(x => x.SizeId == large.SizeId).IsDefault);
            Assert.False(checkAfterDefault.FoodSizes.Single(x => x.SizeId == small.SizeId).IsDefault);
        }

        Db.ChangeTracker.Clear();
        Assert.True(await FoodSizes.DeleteAsync(food.FoodId, large.SizeId));
        using (var checkAfterDelete = NewContext())
        {
            var deleted = checkAfterDelete.FoodSizes.Single(x => x.SizeId == large.SizeId);
            Assert.False(deleted.IsActive);
            Assert.False(deleted.IsDefault);
        }

        Assert.False(await FoodSizes.DeleteAsync(food.FoodId, 999999));
        Assert.False(await FoodSizes.SetDefaultAsync(food.FoodId, 999999));
    }

    // ============================ TOPPING ============================

    [Fact]
    public async Task Topping_Create_RejectsDuplicateName()
    {
        await Toppings.CreateAsync(new CreateToppingRequest { ToppingName = "Cheese", ToppingPrice = 5m });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Toppings.CreateAsync(new CreateToppingRequest
        {
            ToppingName = "Cheese",
            ToppingPrice = 6m
        }));
        Assert.Equal("Topping already exists", ex.Message);
    }

    [Fact]
    public async Task Topping_Update_RejectsDuplicateName_AndReturnsNullWhenMissing()
    {
        await Toppings.CreateAsync(new CreateToppingRequest { ToppingName = "A", ToppingPrice = 1m });
        var second = await Toppings.CreateAsync(new CreateToppingRequest { ToppingName = "B", ToppingPrice = 2m });

        Assert.Null(await Toppings.UpdateAsync(999999, new UpdateToppingRequest { ToppingName = "C", ToppingPrice = 1m }));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Toppings.UpdateAsync(second.ToppingId, new UpdateToppingRequest
        {
            ToppingName = "A",
            ToppingPrice = 2m
        }));
        Assert.Equal("Topping name already exists", ex.Message);
    }

    [Fact]
    public async Task Topping_Availability_And_SoftDelete()
    {
        var topping = await Toppings.CreateAsync(new CreateToppingRequest { ToppingName = "Cheese", ToppingPrice = 5m, IsAvailable = true });

        Assert.True(await Toppings.UpdateAvailabilityAsync(topping.ToppingId, false));
        Assert.False(Db.Toppings.Single(x => x.ToppingId == topping.ToppingId).IsAvailable);
        Assert.False(await Toppings.UpdateAvailabilityAsync(999999, true));

        Assert.True(await Toppings.DeleteAsync(topping.ToppingId));
        var stored = Db.Toppings.Single(x => x.ToppingId == topping.ToppingId);
        Assert.False(stored.IsActive);
        Assert.False(stored.IsAvailable);
        Assert.False(await Toppings.DeleteAsync(999999));
    }

    [Fact]
    public async Task Topping_GetAll_ExcludesInactive_UnlessRequested()
    {
        var active = await Toppings.CreateAsync(new CreateToppingRequest { ToppingName = "Active", ToppingPrice = 1m });
        await Toppings.DeleteAsync(active.ToppingId);
        var visible = await Toppings.CreateAsync(new CreateToppingRequest { ToppingName = "Visible", ToppingPrice = 1m });

        var visibleOnly = await Toppings.GetAllAsync();
        var all = await Toppings.GetAllAsync(includeInactive: true);

        Assert.Contains(visibleOnly, x => x.ToppingId == visible.ToppingId);
        Assert.DoesNotContain(visibleOnly, x => x.ToppingId == active.ToppingId);
        Assert.Contains(all, x => x.ToppingId == active.ToppingId);
        Assert.Null(await Toppings.GetByIdAsync(999999));
    }

    [Fact]
    public async Task Topping_CanBeRecreatedWithSameNameAfterSoftDelete_FilteredUniqueIndex()
    {
        // Nhóm B6: unique index trên toppings.ToppingName nay có HasFilter(IsActive=1),
        // nên bản ghi đã soft-delete không còn chiếm tên.
        var topping = await Toppings.CreateAsync(new CreateToppingRequest { ToppingName = "Recycled", ToppingPrice = 1m });
        await Toppings.DeleteAsync(topping.ToppingId);

        var recreated = await Toppings.CreateAsync(new CreateToppingRequest
        {
            ToppingName = "Recycled",
            ToppingPrice = 2m
        });

        Assert.NotEqual(topping.ToppingId, recreated.ToppingId);
        Assert.Equal("Recycled", recreated.ToppingName);
        Assert.Equal(2m, recreated.ToppingPrice);
        Assert.True(recreated.IsActive);
    }

    // ============================ FOOD TOPPING ============================

    [Fact]
    public async Task FoodTopping_Get_ThrowsWhenFoodMissing_AndReturnsEmptyWhenUnassigned()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);

        var ex = await Assert.ThrowsAsync<KeyNotFoundException>(() => FoodToppings.GetToppingsByFoodIdAsync(999999));
        Assert.Equal("Food not found", ex.Message);

        Assert.Empty(await FoodToppings.GetToppingsByFoodIdAsync(food.FoodId));
    }

    [Fact]
    public async Task FoodTopping_Assign_ValidatesFoodTopping_AndDuplicates()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);
        var topping = SeedTopping();

        await Assert.ThrowsAsync<KeyNotFoundException>(() => FoodToppings.AssignAsync(999999, topping.ToppingId));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => FoodToppings.AssignAsync(food.FoodId, 999999));

        var inactive = SeedTopping(isActive: false);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => FoodToppings.AssignAsync(food.FoodId, inactive.ToppingId));

        Assert.True(await FoodToppings.AssignAsync(food.FoodId, topping.ToppingId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => FoodToppings.AssignAsync(food.FoodId, topping.ToppingId));

        var result = await FoodToppings.GetToppingsByFoodIdAsync(food.FoodId);
        Assert.Single(result);
        Assert.Equal(topping.ToppingId, result[0].ToppingId);
    }

    [Fact]
    public async Task FoodTopping_Get_FiltersOutInactiveToppings()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);
        var topping = SeedTopping();
        Db.FoodToppings.Add(new FoodTopping { FoodId = food.FoodId, ToppingId = topping.ToppingId });
        Db.SaveChanges();
        topping.IsActive = false;
        Db.SaveChanges();

        Assert.Empty(await FoodToppings.GetToppingsByFoodIdAsync(food.FoodId));
    }

    [Fact]
    public async Task FoodTopping_Remove_ReturnsTrueThenFalse()
    {
        var category = SeedCategory();
        var food = SeedFood(category.CategoryId);
        var topping = SeedTopping();
        Db.FoodToppings.Add(new FoodTopping { FoodId = food.FoodId, ToppingId = topping.ToppingId });
        Db.SaveChanges();
        Db.ChangeTracker.Clear();

        Assert.True(await FoodToppings.RemoveAsync(food.FoodId, topping.ToppingId));
        Assert.False(await FoodToppings.RemoveAsync(food.FoodId, topping.ToppingId));
    }
}
