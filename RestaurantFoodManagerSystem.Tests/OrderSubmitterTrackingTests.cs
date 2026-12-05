using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace RestaurantFoodManagerSystem.Tests;

public sealed class OrderSubmitterTrackingTests : TestBase
{
    private void Login(Users user, params string[] roles)
    {
        CurrentUser.UserId = user.Id;
        CurrentUser.RoleList.Clear();
        CurrentUser.RoleList.AddRange(roles);
    }

    private async Task<(OrderScenario Scenario, Order Order)> Create(int quantity = 3, params string[] roles)
    {
        var s = SeedOrderScenario(stock: 1000m);
        s.Table.QrToken = Guid.NewGuid().ToString("N");
        Db.SaveChanges();
        Login(s.Staff, roles.Length == 0 ? [AuthPolicies.Roles.Customer] : roles);
        var order = await Orders.CreateAsync(new CreateOrderRequest
        {
            TableId = s.Table.TableId, CreatedBy = s.Staff.Id, TableQrToken = s.Table.QrToken,
            Items = [new CreateOrderItemRequest { SizeId = s.Size.SizeId, Quanlity = quantity }]
        }, default);
        return (s, order);
    }

    [Theory]
    [InlineData("Customer", null, "Customer")]
    [InlineData("Customer", "Waiter", "Staff")]
    [InlineData("Customer", "Admin", "Staff")]
    [InlineData("Waiter", null, "Staff")]
    public async Task Creation_SnapshotsTheEffectiveCaller_NotBodyOrCustomerAssociation(string role, string? extraRole, string type)
    {
        var s = SeedOrderScenario();
        s.Table.QrToken = "fixture-qr"; Db.SaveChanges();
        var sender = SeedUser();
        Login(sender, extraRole is null ? [role] : [role, extraRole]);
        var order = await Orders.CreateAsync(new CreateOrderRequest
        {
            TableId = s.Table.TableId, CreatedBy = s.Staff.Id, TableQrToken = s.Table.QrToken,
            Items = [new CreateOrderItemRequest { SizeId = s.Size.SizeId, Quanlity = 1 }]
        }, default);
        using var check = NewContext();
        var ticket = await check.KitchenOrders.SingleAsync();
        Assert.Equal(sender.Id, ticket.SubmittedByUserId);
        Assert.Equal(type, ticket.SubmittedByType);
        Assert.Equal(KitchenSubmissionKinds.OrderSubmission, ticket.SubmissionKind);
        Assert.Equal(sender.Id, order.CreatedBy);
    }

    [Fact]
    public async Task MixedOrder_EachRoundKeepsItsSender_AndInternalDetailHasAllLineLinks()
    {
        var (s, order) = await Create();
        var waiter = SeedUser(); waiter.UserFullName = "Nhân viên gọi thêm"; Db.SaveChanges();
        Login(waiter, AuthPolicies.Roles.Waiter);
        var add = new AddOrderItemsRequest { ChangedBy = s.Staff.Id, Items = [new CreateOrderItemRequest { SizeId = s.Size.SizeId, Quanlity = 1 }] };
        await Orders.AddItemsIdempotentAsync(order.OrderId, add, "staff-round", default);
        await Orders.AddItemsIdempotentAsync(order.OrderId, add, "staff-round", default);
        Login(s.Staff, AuthPolicies.Roles.Customer);
        await Orders.AddItemsAsync(order.OrderId, new AddOrderItemsRequest
        {
            ChangedBy = waiter.Id, TableQrToken = s.Table.QrToken,
            Items = [new CreateOrderItemRequest { SizeId = s.Size.SizeId, Quanlity = 1 }]
        }, default);
        Login(waiter, AuthPolicies.Roles.Cashier);
        var detail = (await Orders.GetAsync(order.OrderId, default))!;
        var submissions = detail.KitchenSubmissions!;
        Assert.Equal(3, submissions.Count);
        Assert.Equal(new int?[] { s.Staff.Id, waiter.Id, s.Staff.Id }, submissions.Select(x => x.SubmittedByUserId));
        Assert.Equal(new[] { "Customer", "Staff", "Customer" }, submissions.Select(x => x.SubmittedByType));
        Assert.All(submissions, x => Assert.Equal(KitchenSubmissionKinds.OrderSubmission, x.SubmissionKind));
        Assert.Equal(detail.Items.Select(x => x.Id).OrderBy(x => x), submissions.SelectMany(x => x.OrderItemIds).OrderBy(x => x));
        var tickets = await Kitchen.GetOrdersAsync();
        Assert.Equal(waiter.UserFullName, tickets.Single(x => x.SubmittedByUserId == waiter.Id).SubmittedByName);
        Assert.Equal(s.Staff.Id, (await Db.Orders.AsNoTracking().SingleAsync()).CreatedBy);
    }

    [Fact]
    public async Task CreateRetry_DoesNotCreateAnotherSubmission()
    {
        var s = SeedOrderScenario(); Login(s.Staff, AuthPolicies.Roles.Waiter);
        var request = new CreateOrderRequest { TableId = s.Table.TableId, Items = [new CreateOrderItemRequest { SizeId = s.Size.SizeId, Quanlity = 2 }] };
        await Orders.CreateIdempotentAsync(request, "create-once", default);
        await Orders.CreateIdempotentAsync(request, "create-once", default);
        Assert.Single(await Db.KitchenOrders.AsNoTracking().ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidTokenActor_NeverFallsBackToOrderOwner_AndDoesNotPersistARound(bool inactive)
    {
        var (_, order) = await Create();
        var invalid = SeedUser(isActive: !inactive);
        CurrentUser.UserId = inactive ? invalid.Id : int.MaxValue;
        CurrentUser.RoleList.Clear(); CurrentUser.RoleList.Add(AuthPolicies.Roles.Waiter);
        var sizeId = (await Db.OrderItems.SingleAsync()).SizeId;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Orders.AddItemsAsync(order.OrderId,
            new AddOrderItemsRequest { ChangedBy = order.CreatedBy, Items = [new CreateOrderItemRequest { SizeId = sizeId, Quanlity = 1 }] }, default));
        using var check = NewContext();
        Assert.Single(await check.KitchenOrders.ToListAsync());
        Assert.Single(await check.OrderItems.ToListAsync());
    }

    [Fact]
    public async Task FailedOrder_HasNoSubmission()
    {
        var s = SeedOrderScenario(stock: 0); Login(s.Staff, AuthPolicies.Roles.Waiter);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Orders.CreateAsync(new CreateOrderRequest
        { TableId = s.Table.TableId, Items = [new CreateOrderItemRequest { SizeId = s.Size.SizeId, Quanlity = 1 }] }, default));
        using var check = NewContext();
        Assert.Empty(await check.KitchenOrders.ToListAsync());
        Assert.Empty(await check.Orders.ToListAsync());
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("Preparing")]
    public async Task IncreasingOnAnOpenTicket_PreservesItsSource_AndAuditsTheEditor(string status)
    {
        var (s, order) = await Create();
        var original = await Db.KitchenOrders.SingleAsync();
        var item = await Db.OrderItems.SingleAsync(); var ki = await Db.KitchenOrderItems.SingleAsync();
        item.Status = ki.Status = status; original.Status = status; order.Status = status == "Preparing" ? "Preparing" : "SentToKitchen";
        await Db.SaveChangesAsync();
        var editor = SeedUser(); Login(editor, AuthPolicies.Roles.Waiter);
        await Orders.AdjustItemQuantityAsync(order.OrderId, item.Id, new AdjustOrderItemQuantityRequest { Delta = 1 }, default);
        using var check = NewContext();
        var ticket = await check.KitchenOrders.SingleAsync();
        Assert.Equal(s.Staff.Id, ticket.SubmittedByUserId);
        Assert.Equal(OrderSubmitterTypes.Customer, ticket.SubmittedByType);
        Assert.Equal(KitchenSubmissionKinds.OrderSubmission, ticket.SubmissionKind);
        Assert.Contains(await check.OrderItemStatusHistories.ToListAsync(), x => x.ChangedBy == editor.Id);
    }

    [Fact]
    public async Task IncreasingAfterReady_CreatesDistinctQuantityIncreaseSubmission_OnceOnRetry()
    {
        var (_, order) = await Create();
        var original = await Db.KitchenOrders.SingleAsync(); var item = await Db.OrderItems.SingleAsync();
        (await Db.KitchenOrderItems.SingleAsync()).Status = item.Status = KitchenStatuses.Completed;
        original.Status = KitchenStatuses.Ready; order.Status = OrderStatuses.Ready; await Db.SaveChangesAsync();
        var editor = SeedUser(); Login(editor, AuthPolicies.Roles.Waiter);
        var request = new AdjustOrderItemQuantityRequest { Delta = 1 };
        await Orders.AdjustItemQuantityIdempotentAsync(order.OrderId, item.Id, request, "increase-once", default);
        await Orders.AdjustItemQuantityIdempotentAsync(order.OrderId, item.Id, request, "increase-once", default);
        using var check = NewContext();
        var tickets = await check.KitchenOrders.OrderBy(x => x.KitchenOrderId).ToListAsync();
        Assert.Equal(2, tickets.Count);
        Assert.Equal(KitchenSubmissionKinds.OrderSubmission, tickets[0].SubmissionKind);
        Assert.Equal(KitchenSubmissionKinds.QuantityIncrease, tickets[1].SubmissionKind);
        Assert.Equal(editor.Id, tickets[1].SubmittedByUserId);
        Assert.Equal(OrderSubmitterTypes.Staff, tickets[1].SubmittedByType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KitchenReceiveSplitAndCancel_NeverReassignTheSubmitter(bool shortage)
    {
        var (s, _) = await Create(); var id = (await Db.KitchenOrderItems.SingleAsync()).Id;
        var chef = SeedUser(); Login(chef, AuthPolicies.Roles.Chef);
        await Kitchen.UpdateItemStatusAsync(id, new KitchenItemStatusRequest { Status = "Preparing" }, default);
        if (shortage) await Kitchen.ReportShortageAsync(id, new ReportShortageRequest { PreparedQuantity = 1, ReasonCode = "PhysicalShortage", Reason = "Nguyên liệu hỏng" }, default);
        else await Kitchen.UpdatePreparedQuantityAsync(id, new PreparedQuantityRequest { PreparedQuantity = 1 }, default);
        using var check = NewContext();
        var ticket = await check.KitchenOrders.SingleAsync();
        Assert.Equal(s.Staff.Id, ticket.SubmittedByUserId);
        Assert.Equal(OrderSubmitterTypes.Customer, ticket.SubmittedByType);
        Assert.Equal(KitchenSubmissionKinds.OrderSubmission, ticket.SubmissionKind);
        Assert.True(await check.KitchenOrderItems.CountAsync() > 1);
        Assert.Contains(await check.OrderItemStatusHistories.ToListAsync(), x => x.ChangedBy == chef.Id);
    }

    [Fact]
    public async Task RoleChangeKeepsSnapshot_WhileNameFollowsCurrentProfile()
    {
        var (s, _) = await Create();
        s.Staff.UserFullName = "Tên mới"; await Db.SaveChangesAsync();
        Login(s.Staff, AuthPolicies.Roles.Waiter);
        var ticket = (await Kitchen.GetOrdersAsync()).Single();
        Assert.Equal(OrderSubmitterTypes.Customer, ticket.SubmittedByType);
        Assert.Equal("Tên mới", ticket.SubmittedByName);
    }

    [Fact]
    public async Task CustomerDetailPreservesOwnership_AndOmitsInternalTrackingFromJson()
    {
        var (s, order) = await Create();
        var own = (await Orders.GetAsync(order.OrderId, default))!;
        Assert.Null(own.KitchenSubmissions);
        Assert.DoesNotContain("kitchenSubmissions", JsonSerializer.Serialize(own, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var stranger = SeedUser(); Login(stranger, AuthPolicies.Roles.Customer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Orders.GetAsync(order.OrderId, default));
        Login(s.Staff, AuthPolicies.Roles.Cashier);
        Assert.Single((await Orders.GetAsync(order.OrderId, default))!.KitchenSubmissions!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CachedReplyRespectsNewCustomerRole_WithoutMutatingCachedInternalData(bool ownsOrder)
    {
        var (s, order) = await Create();
        var sender = ownsOrder ? s.Staff : SeedUser(); Login(sender, AuthPolicies.Roles.Waiter);
        var request = new AddOrderItemsRequest { TableQrToken = s.Table.QrToken, Items = [new CreateOrderItemRequest { SizeId = s.Size.SizeId, Quanlity = 1 }] };
        var staffReply = await Orders.AddItemsIdempotentAsync(order.OrderId, request, "role-transition", default);
        Assert.Equal(2, staffReply!.KitchenSubmissions!.Count);
        Login(sender, AuthPolicies.Roles.Customer);
        if (ownsOrder) Assert.Null((await Orders.AddItemsIdempotentAsync(order.OrderId, request, "role-transition", default))!.KitchenSubmissions);
        else await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Orders.AddItemsIdempotentAsync(order.OrderId, request, "role-transition", default));
        Login(sender, AuthPolicies.Roles.Waiter);
        Assert.Equal(2, (await Orders.AddItemsIdempotentAsync(order.OrderId, request, "role-transition", default))!.KitchenSubmissions!.Count);
        Assert.Equal(2, await Db.KitchenOrders.CountAsync());
    }

    [Fact]
    public async Task LegacyTicketRemainsUnclassified_AndClosedTicketCanBeReadAgain()
    {
        var (_, order) = await Create(); var entity = await Db.KitchenOrders.SingleAsync();
        entity.SubmittedByUserId = null; entity.SubmittedByType = null; entity.SubmissionKind = null; entity.Status = KitchenStatuses.Completed;
        await Db.SaveChangesAsync();
        var reader = SeedUser(); Login(reader, AuthPolicies.Roles.Chef);
        var ticket = (await Kitchen.GetTicketAsync(entity.KitchenOrderId, default))!;
        Assert.Null(ticket.SubmittedByName); Assert.Null(ticket.SubmittedByType); Assert.Null(ticket.SubmissionKind);
        var source = Assert.Single((await Orders.GetAsync(order.OrderId, default))!.KitchenSubmissions!);
        Assert.Null(source.SubmittedByType); Assert.NotEmpty(source.OrderItemIds);
    }

    [Fact]
    public async Task QueueCanFindUnknownSenders_IncludingLegacyAndBlankNames()
    {
        var owner = SeedUser(); var unnamed = SeedUser(); unnamed.UserFullName = "   ";
        var table = SeedTable(); await Db.SaveChangesAsync(); var order = SeedOrder(table.TableId, owner.Id);
        Db.KitchenOrders.AddRange(
            new KitchenOrder { OrderId = order.OrderId, Status = "Pending", SentAt = DateTime.UtcNow },
            new KitchenOrder { OrderId = order.OrderId, Status = "Pending", SentAt = DateTime.UtcNow, SubmittedByUserId = unnamed.Id, SubmittedByType = "Staff" },
            new KitchenOrder { OrderId = order.OrderId, Status = "Pending", SentAt = DateTime.UtcNow, SubmittedByUserId = owner.Id, SubmittedByType = "Staff" });
        await Db.SaveChangesAsync();
        var json = JsonSerializer.SerializeToElement(await Kitchen.GetQueueAsync(1, 10, "Chưa xác định", null, null, default), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(2, json.GetProperty("total").GetInt32());
        Assert.Equal(2, json.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task QueueSearchUsesDisplayedSenderBeforePagination_AndDoesNotMatchTheOrderOpener()
    {
        var owner = SeedUser(); owner.UserFullName = "Người mở cũ";
        var sender = SeedUser(); sender.UserFullName = "Ngọc Đông"; var table = SeedTable();
        await Db.SaveChangesAsync(); var order = SeedOrder(table.TableId, owner.Id);
        for (var i = 0; i < 13; i++) Db.KitchenOrders.Add(new KitchenOrder
        { OrderId = order.OrderId, Status = "Pending", SentAt = DateTime.UtcNow.AddMinutes(-20 + i), SubmittedByUserId = sender.Id, SubmittedByType = "Customer", SubmissionKind = "OrderSubmission" });
        await Db.SaveChangesAsync();
        var json = JsonSerializer.SerializeToElement(await Kitchen.GetQueueAsync(2, 10, "Ngọc Đông", null, null, default), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(13, json.GetProperty("total").GetInt32());
        Assert.Equal(3, json.GetProperty("items").GetArrayLength());
        Assert.All(json.GetProperty("items").EnumerateArray(), x => Assert.Equal("Ngọc Đông", x.GetProperty("submittedByName").GetString()));
        var oldName = JsonSerializer.SerializeToElement(await Kitchen.GetQueueAsync(1, 10, owner.UserFullName, null, null, default), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(0, oldName.GetProperty("total").GetInt32());
    }
}
