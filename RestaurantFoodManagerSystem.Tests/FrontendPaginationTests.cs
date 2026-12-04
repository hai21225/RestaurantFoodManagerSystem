using System.Text.Json;
using Xunit;

namespace RestaurantFoodManagerSystem.Tests;

public sealed class FrontendPaginationTests : TestBase
{
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    [Fact]
    public async Task AdminTablesAreasSizesAndLinks_FilterBeforePagingTenRows()
    {
        Assert.Equal(10, Paging.DefaultPageSize);
        for (var i = 0; i < 25; i++) { SeedTable(); SeedTableArea($"Paging area {i:D2}"); }
        var tablePage = Json(await Tables.GetPageAsync(2, 10, null, true, default));
        Assert.Equal(25, tablePage.GetProperty("total").GetInt32());
        Assert.Equal(10, tablePage.GetProperty("items").GetArrayLength());
        var last = Json(await Tables.GetPageAsync(3, 10, null, true, default));
        Assert.Equal(5, last.GetProperty("items").GetArrayLength());
        var areas = Json(await new TableAreaService(Db).GetPageAsync(3, 10, "Paging area", true, default));
        Assert.Equal(25, areas.GetProperty("total").GetInt32()); Assert.Equal(5, areas.GetProperty("items").GetArrayLength());
        var food = SeedFood(SeedCategory().CategoryId);
        for (var i = 0; i < 25; i++)
        {
            SeedSize(food.FoodId, 10m, i == 0, $"Size {i:D2}");
            var topping = SeedTopping();
            Db.FoodToppings.Add(new FoodTopping { FoodId = food.FoodId, ToppingId = topping.ToppingId });
        }
        Db.SaveChanges();
        var sizes = Json(await new FoodSizeService(Db).GetPageAsync(food.FoodId, 2, 10, null, true, default));
        Assert.Equal(25, sizes.GetProperty("total").GetInt32()); Assert.Equal(10, sizes.GetProperty("items").GetArrayLength());
        var filtered = Json(await new FoodSizeService(Db).GetPageAsync(food.FoodId, 1, 10, "Size 24", true, default));
        Assert.Equal(1, filtered.GetProperty("total").GetInt32());
        var links = Json(await new FoodToppingService(Db).GetPageAsync(food.FoodId, 3, 10, null, default));
        Assert.Equal(25, links.GetProperty("total").GetInt32()); Assert.Equal(5, links.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task TablesAndPublicEndpoints_FilterByAreaStatusAndHideSensitiveFields()
    {
        var staff = SeedUser();
        var area1 = SeedTableArea("Sảnh A");
        var area2 = SeedTableArea("Sảnh B");
        var tEmpty = SeedTable(); tEmpty.AreaId = area1.AreaId; tEmpty.TableNumber = "A01";
        var tOccupied = SeedTable(); tOccupied.AreaId = area1.AreaId; tOccupied.TableNumber = "A02";
        var tReserved = SeedTable(); tReserved.AreaId = area2.AreaId; tReserved.TableNumber = "B01";
        var tMaint = SeedTable(); tMaint.AreaId = area2.AreaId; tMaint.TableNumber = "B02"; tMaint.Status = RestaurantTableStatuses.Maintenance;
        var tDeleted = SeedTable(); tDeleted.AreaId = area1.AreaId; tDeleted.TableNumber = "A03"; tDeleted.IsActive = false;
        Db.SaveChanges();

        SeedOrder(tOccupied.TableId, staff.Id, OrderStatuses.Pending);
        Db.TableReservations.Add(new TableReservation
        {
            TableId = tReserved.TableId, CustomerName = "Khách giữ", CustomerPhone = "0900000001",
            PartySize = 4, ReservedFrom = DateTime.UtcNow.AddMinutes(30), ReservedTo = DateTime.UtcNow.AddHours(2),
            Status = TableReservationStatuses.Confirmed
        });
        for (var i = 0; i < 12; i++)
        {
            Db.Promotions.Add(new Promotion
            {
                Name = $"Public KM {i:D2}", IsActive = true, DiscountType = "Percent", DiscountValue = 10,
                StartAt = DateTime.UtcNow.AddDays(-1), EndAt = DateTime.UtcNow.AddDays(2)
            });
        }
        Db.Promotions.Add(new Promotion
        {
            Name = "Expired KM", IsActive = true, DiscountType = "Percent", DiscountValue = 20,
            StartAt = DateTime.UtcNow.AddDays(-5), EndAt = DateTime.UtcNow.AddDays(-1)
        });
        Db.SaveChanges();

        var emptyPage = Json(await Tables.GetPageAsync(1, 10, null, null, null, area1.AreaId.ToString(), "empty", default));
        Assert.Equal(1, emptyPage.GetProperty("total").GetInt32());
        Assert.Equal("A01", emptyPage.GetProperty("items")[0].GetProperty("tableNumber").GetString());
        Assert.Equal(1, emptyPage.GetProperty("summary").GetProperty("empty").GetInt32());
        Assert.Equal(1, emptyPage.GetProperty("summary").GetProperty("serving").GetInt32());
        Assert.Equal(1, emptyPage.GetProperty("summary").GetProperty("reserved").GetInt32());
        Assert.Equal(1, emptyPage.GetProperty("summary").GetProperty("inactive").GetInt32());

        var byId = Json(await Tables.GetPageAsync(1, 10, null, true, tOccupied.TableId, null, null, default));
        Assert.Equal(1, byId.GetProperty("total").GetInt32());
        Assert.Equal("Occupied", byId.GetProperty("items")[0].GetProperty("status").GetString());

        var pubTables = Json(await Tables.GetPublicPageAsync(1, 10, area1.AreaId, null, default));
        Assert.Equal(2, pubTables.GetProperty("total").GetInt32());
        Assert.Equal(1, pubTables.GetProperty("availableTotal").GetInt32());
        Assert.False(pubTables.GetProperty("items")[0].TryGetProperty("qrToken", out _));
        Assert.False(pubTables.GetProperty("items")[0].TryGetProperty("activeReservation", out _));

        var pubPromos = Json(await new PromotionService(Db).GetActivePublicPageAsync(2, 10, default));
        Assert.Equal(12, pubPromos.GetProperty("total").GetInt32());
        Assert.Equal(2, pubPromos.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task MenuPage_BoundsPayloadAndPreservesVietnameseAndInitialSearch()
    {
        var category = SeedCategory();
        var ingredient = SeedIngredient(100);
        for (var i = 0; i < 25; i++)
        {
            var food = SeedFood(category.CategoryId);
            if (i == 23) food.FoodName = "Bò lúc lắc";
            if (i == 24) food.FoodName = "Phở Bò Tái";
            var size = SeedSize(food.FoodId, 50m);
            SeedRecipe(size.SizeId, (ingredient.IngredientId, 1m));
        }
        Db.SaveChanges();
        var page = Json(await Menu.GetPageAsync(2, 20, null, null, null, default));
        Assert.Equal(25, page.GetProperty("total").GetInt32());
        Assert.Equal(5, page.GetProperty("items").EnumerateArray().Sum(c => c.GetProperty("foods").GetArrayLength()));
        var search = Json(await Menu.GetPageAsync(1, 20, null, null, "bo", default));
        Assert.Equal(2, search.GetProperty("total").GetInt32());
        var initials = Json(await Menu.GetPageAsync(1, 20, null, null, "BLL", default));
        Assert.Equal(1, initials.GetProperty("total").GetInt32());
        Assert.Equal("Bò lúc lắc", initials.GetProperty("items")[0].GetProperty("foods")[0].GetProperty("foodName").GetString());
        var terms = Json(await Menu.GetPageAsync(1, 20, null, null, "tai pho", default));
        Assert.Equal(1, terms.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Users_FilterBeforePage_KeepSummaryAndAdminsOutsidePage()
    {
        var admin = SeedUser();
        var role = SeedRole("Admin");
        Db.UserRoles.Add(new UserRoles { UserId = admin.Id, RoleId = role.RoleId });
        for (var i = 0; i < 24; i++) SeedUser();
        Db.SaveChanges();
        var service = new UserService(Db);
        var result = Json(await service.GetPageAsync(2, 20, "staff", null, null, null));
        Assert.Equal(25, result.GetProperty("total").GetInt32());
        Assert.Equal(5, result.GetProperty("items").GetArrayLength());
        Assert.Equal(admin.Id, result.GetProperty("activeAdminIds")[0].GetInt32());
        var empty = Json(await service.GetPageAsync(1, 20, "staff", null, null, "no-match-paging-test"));
        Assert.Equal(0, empty.GetProperty("total").GetInt32());
        Assert.Equal(25, empty.GetProperty("summary").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task InventoryAndIngredients_FilterAllRows_KeepSummary()
    {
        for (var i = 0; i < 24; i++) SeedIngredient(100, 1);
        var low = SeedIngredient(0, 1);
        var page = Json(await InventorySvc.GetPageAsync(2, 20, null, "all", default));
        Assert.Equal(25, page.GetProperty("total").GetInt32());
        Assert.Equal(5, page.GetProperty("items").GetArrayLength());
        var alerts = Json(await InventorySvc.GetPageAsync(1, 20, null, "low", default));
        Assert.Equal(1, alerts.GetProperty("total").GetInt32());
        Assert.Equal(low.IngredientId, alerts.GetProperty("items")[0].GetProperty("ingredient").GetProperty("ingredientId").GetInt32());
        var ingredients = Json(await Ingredients.GetPageAsync(1, 20, low.Name, true, "all", default));
        Assert.Equal(1, ingredients.GetProperty("total").GetInt32());
        Assert.Equal(25, ingredients.GetProperty("summary").GetProperty("active").GetInt32());
        Assert.False(await Ingredients.IsUnitLockedAsync(low.IngredientId, default));
        var scenario = SeedOrderScenario();
        Assert.True(await Ingredients.IsUnitLockedAsync(scenario.Ingredient.IngredientId, default));
    }

    [Fact]
    public async Task RecipeCatalog_PagesSizesAndFiltersBeforePaging()
    {
        var ingredient = SeedIngredient(100);
        var category = SeedCategory();
        for (var i = 0; i < 23; i++)
        {
            var food = SeedFood(category.CategoryId);
            var size = SeedSize(food.FoodId, 50m);
            SeedRecipe(size.SizeId, (ingredient.IngredientId, 1m));
        }
        var page = Json(await Recipes.GetCatalogPageAsync(2, 20, null, null, "configured", default));
        Assert.Equal(23, page.GetProperty("total").GetInt32());
        Assert.Equal(3, page.GetProperty("items").GetArrayLength());
        Assert.Equal(3, page.GetProperty("recipes").GetArrayLength());
        var missing = Json(await Recipes.GetCatalogPageAsync(1, 20, null, null, "missing", default));
        Assert.Equal(0, missing.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Queue_PagesSelectedGroup_AndCountsAllOpenOrders()
    {
        var staff = SeedUser();
        var table = SeedTable();
        for (var i = 0; i < 25; i++) SeedOrder(table.TableId, staff.Id, "Ready");
        for (var i = 0; i < 7; i++) SeedOrder(table.TableId, staff.Id, "Preparing");
        SeedOrder(table.TableId, staff.Id, "Paid");
        var page = Json(await Orders.GetQueueAsync(new OrderListQuery { Page = 2, PageSize = 20, Status = "ready-group" }, default));
        Assert.Equal(25, page.GetProperty("total").GetInt32());
        Assert.Equal(5, page.GetProperty("items").GetArrayLength());
        Assert.Equal(25, page.GetProperty("readyTotal").GetInt32());
        Assert.Equal(7, page.GetProperty("kitchenTotal").GetInt32());
    }

    [Fact]
    public async Task KitchenQueue_PagesAndSortsBeforeHydration_AndReadsClosedFocus()
    {
        var staff = SeedUser(); var table = SeedTable();
        for (var i = 0; i < 25; i++)
            Db.KitchenOrders.Add(new KitchenOrder { OrderId = SeedOrder(table.TableId, staff.Id).OrderId,
                Status = "Pending", SentAt = DateTime.UtcNow.AddMinutes(i), Priority = i == 24 ? 9 : 0 });
        var closed = new KitchenOrder { OrderId = SeedOrder(table.TableId, staff.Id).OrderId, Status = "Completed", SentAt = DateTime.UtcNow };
        Db.KitchenOrders.Add(closed); Db.SaveChanges();
        var page = Json(await Kitchen.GetQueueAsync(2, 20, null, "all", "oldest", default));
        Assert.Equal(25, page.GetProperty("total").GetInt32());
        Assert.Equal(5, page.GetProperty("items").GetArrayLength());
        var urgent = Json(await Kitchen.GetQueueAsync(1, 20, null, "high", "priority", default));
        Assert.Equal(1, urgent.GetProperty("total").GetInt32());
        Assert.Equal(9, urgent.GetProperty("items")[0].GetProperty("priority").GetInt32());
        var empty = Json(await Kitchen.GetQueueAsync(1, 20, "no-match-paging-test", "all", "oldest", default));
        Assert.Equal(0, empty.GetProperty("total").GetInt32());
        Assert.Equal(closed.KitchenOrderId, (await Kitchen.GetTicketAsync(closed.KitchenOrderId, default))!.KitchenOrderId);
    }

    [Fact]
    public async Task ProfitabilityPage_KeepsFullPeriodTotalsAndExport()
    {
        var staff = SeedUser(); var table = SeedTable(); var category = SeedCategory();
        var order = SeedOrder(table.TableId, staff.Id, "Paid");
        for (var i = 0; i < 25; i++)
        {
            var food = SeedFood(category.CategoryId); var size = SeedSize(food.FoodId, 10m);
            Db.OrderItems.Add(new OrderItem { OrderId = order.OrderId, SizeId = size.SizeId, Quanlity = 1, UnitPrice = 10m, Status = "Completed" });
        }
        Db.Payments.Add(new Payment { OrderId = order.OrderId, Amount = 250m, PaymentMethod = "Cash", Status = "Paid",
            TransactionCode = "paging-profit", PaidAt = DateTime.UtcNow, CreatedBy = staff.Id }); Db.SaveChanges();
        var query = new RevenueReportQuery { Period = "day", Date = (DateTime.UtcNow + VietnamTime.Offset).Date };
        var full = await Reports.GetProfitabilityAsync(query);
        var page = Json(await Reports.GetProfitabilityPageAsync(query, 2, 20, default));
        Assert.Equal(25, page.GetProperty("total").GetInt32()); Assert.Equal(5, page.GetProperty("items").GetArrayLength());
        Assert.Equal(full.TotalRevenue, page.GetProperty("totalRevenue").GetDecimal());
        Assert.Equal(full.TotalCogs, page.GetProperty("totalCogs").GetDecimal());
        var csv = System.Text.Encoding.UTF8.GetString(await Reports.ExportProfitabilityCsvAsync(query));
        Assert.Contains("TOTAL", csv); Assert.True(csv.Split('\n').Length >= 27);
    }

    [Fact]
    public async Task AdministrationCatalogs_PageAndFilterEntireDataset()
    {
        for (var i = 0; i < 25; i++)
        {
            SeedCategory();
            Db.Toppings.Add(new Topping { ToppingName = $"Topping {i:D2}", IsActive = true, IsAvailable = true });
            Db.Promotions.Add(new Promotion { Name = $"Promo {i:D2}", IsActive = true, DiscountType = "Percent",
                DiscountValue = 10, StartAt = DateTime.UtcNow, EndAt = DateTime.UtcNow.AddDays(1) });
        }
        Db.SaveChanges();
        var category = Json(await new CategoryService(Db).GetPageAsync(2, 20, null, true, default));
        Assert.Equal(25, category.GetProperty("total").GetInt32()); Assert.Equal(5, category.GetProperty("items").GetArrayLength());
        var topping = Json(await new ToppingService(Db).GetPageAsync(1, 20, "Topping 24", true, default));
        Assert.Equal(1, topping.GetProperty("total").GetInt32());
        var promotions = Json(await new PromotionService(Db).GetPageAsync(2, 20, null, true, default));
        Assert.Equal(25, promotions.GetProperty("total").GetInt32()); Assert.Equal(5, promotions.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task ShiftHistory_PagesAtDatabaseAndUsesStableOrder()
    {
        var staff = SeedUser();
        for (var i = 0; i < 25; i++) Db.CashierShifts.Add(new CashierShift { CashierUserId = staff.Id,
            OpenedAt = DateTime.UtcNow.Date, Status = "Closed", OpeningCash = i });
        Db.SaveChanges();
        var service = new CashierShiftService(Db, CurrentUser, Microsoft.Extensions.Logging.Abstractions.NullLogger<CashierShiftService>.Instance);
        var page = Json(await service.GetPageAsync(2, 20, default));
        Assert.Equal(25, page.GetProperty("total").GetInt32());
        Assert.Equal(5, page.GetProperty("items").GetArrayLength());
        Assert.Equal(4, page.GetProperty("items")[0].GetProperty("openingCash").GetDecimal());
    }

    [Fact]
    public async Task ReservationPage_RestrictsCustomerOwnershipBeforeCounting()
    {
        var user = SeedUser();
        var other = SeedUser();
        var table = SeedTable();
        var service = new ReservationService(Db, CurrentUser, Momo);
        CurrentUser.UserId = user.Id;
        CurrentUser.RoleList.Add("Customer");
        var from = DateTime.UtcNow.AddDays(5);
        for (var i = 0; i < 23; i++)
        {
            await service.CreateAsync(new CreateReservationRequest { TableId = table.TableId, CustomerName = "Paging customer",
                CustomerPhone = "0000000000", PartySize = 2, ReservedFrom = from.AddHours(i * 4), ReservedTo = from.AddHours(i * 4 + 2) }, default);
        }
        CurrentUser.UserId = other.Id;
        await service.CreateAsync(new CreateReservationRequest { TableId = table.TableId, CustomerName = "Other customer",
            CustomerPhone = "0000000001", PartySize = 2, ReservedFrom = from.AddDays(20), ReservedTo = from.AddDays(20).AddHours(2) }, default);
        CurrentUser.UserId = user.Id;
        var page = await service.GetPageAsync(new ReservationListQuery(), 2, 20, null, true, false, default);
        Assert.Equal(23, page.Total);
        Assert.Equal(3, page.Items.Count);
        Assert.All(page.Items, row => Assert.Equal(user.Id, row.CustomerUserId));
    }
}
