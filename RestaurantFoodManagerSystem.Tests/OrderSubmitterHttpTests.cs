using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;
using Xunit;

namespace RestaurantFoodManagerSystem.Tests;

public sealed class OrderSubmitterHttpTests : IClassFixture<EnforcedRestaurantApiFactory>
{
    private readonly EnforcedRestaurantApiFactory _factory;
    public OrderSubmitterHttpTests(EnforcedRestaurantApiFactory factory) => _factory = factory;

    private (HttpClient Client, int Id) Client(string role)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var suffix = Guid.NewGuid().ToString("N");
        var user = new Users { UserName = suffix, UserPassword = "test-only", UserEmail = suffix + "@test.local", UserPhone = "0", UserFullName = "Submitter " + role, IsActive = true, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.Users.Add(user); db.SaveChanges();
        var token = scope.ServiceProvider.GetRequiredService<TokenService>().CreateToken(new UserDto
        { UserId = user.Id, UserName = user.UserName, FullName = user.UserFullName, TokenVersion = user.TokenVersion }, [role]);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (client, user.Id);
    }

    [Fact]
    public async Task RealJwtRequestsTrackMixedRounds_AndExposeTrackingOnlyToInternalRoles()
    {
        var (customer, customerId) = Client("Customer");
        var (waiter, waiterId) = Client("Waiter");
        var (chef, _) = Client("Chef");
        var (cashier, _) = Client("Cashier");
        using var customerClient = customer; using var waiterClient = waiter; using var chefClient = chef; using var cashierClient = cashier;
        int tableId, sizeId;
        var qr = Guid.NewGuid().ToString("N");
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var table = new RestaurantTable { TableNumber = "SUB-" + Guid.NewGuid().ToString("N")[..8], Capacity = 4, IsActive = true, Status = "Available", QrToken = qr };
            db.RestaurantTables.Add(table); db.SaveChanges(); tableId = table.TableId;
            sizeId = db.FoodSizes.Where(x => x.IsActive && db.Recipes.Any(r => r.SizeId == x.SizeId && r.IsActive && db.RecipeIngredients.Any(i => i.RecipeId == r.RecipeId)))
                .OrderBy(x => x.SizeId).Select(x => x.SizeId).First();
        }
        var create = await customer.PostAsJsonAsync("/api/orders", new { tableId, tableQrToken = qr, createdBy = waiterId, items = new[] { new { sizeId, quantity = 2 } } });
        create.EnsureSuccessStatusCode();
        var created = await create.Content.ReadFromJsonAsync<JsonElement>();
        var orderId = created.GetProperty("orderId").GetInt32();
        var own = await customer.GetFromJsonAsync<JsonElement>($"/api/orders/{orderId}");
        Assert.False(own.TryGetProperty("kitchenSubmissions", out _));

        waiter.DefaultRequestHeaders.Add("Idempotency-Key", "tracking-" + Guid.NewGuid().ToString("N"));
        for (var retry = 0; retry < 2; retry++)
        {
            var add = await waiter.PostAsJsonAsync($"/api/orders/{orderId}/items", new { changedBy = customerId, items = new[] { new { sizeId, quantity = 1 } } });
            add.EnsureSuccessStatusCode();
        }
        var detail = await cashier.GetFromJsonAsync<JsonElement>($"/api/orders/{orderId}");
        var rounds = detail.GetProperty("kitchenSubmissions").EnumerateArray().ToList();
        Assert.Equal(2, rounds.Count);
        Assert.Equal("Customer", rounds[0].GetProperty("submittedByType").GetString());
        Assert.Equal(customerId, rounds[0].GetProperty("submittedByUserId").GetInt32());
        Assert.Equal("Staff", rounds[1].GetProperty("submittedByType").GetString());
        Assert.Equal(waiterId, rounds[1].GetProperty("submittedByUserId").GetInt32());
        foreach (var round in rounds)
        {
            Assert.Equal("OrderSubmission", round.GetProperty("submissionKind").GetString());
            var ticketId = round.GetProperty("kitchenOrderId").GetInt32();
            var ticket = await chef.GetFromJsonAsync<JsonElement>($"/api/management/kitchen/orders/{ticketId}");
            Assert.Equal(round.GetProperty("submittedByName").GetString(), ticket.GetProperty("submittedByName").GetString());
            Assert.Single(round.GetProperty("orderItemIds").EnumerateArray());
        }
        var (stranger, _) = Client("Customer");
        using var strangerClient = stranger;
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/orders/{orderId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.GetAsync($"/api/users/{customerId}")).StatusCode);
    }
}
