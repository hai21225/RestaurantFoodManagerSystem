using System.Text.Json;
using RestaurantFoodManagerSystem.Application.DTO.Ai;
using RestaurantFoodManagerSystem.Application.Services.Ai;
using RestaurantFoodManagerSystem.Infrastructure.Ai;
using Xunit;

namespace RestaurantFoodManagerSystem.Tests;

public sealed class AiMenuRegressionTests : TestBase
{
    private int Dish(string name, decimal price, string categoryName = "Món chính", string ingredientName = "Gạo", decimal stock = 100m)
    {
        var category = Db.Categories.SingleOrDefault(x => x.CategoryName == categoryName) ?? SeedCategory(categoryName);
        var food = SeedFood(category.CategoryId, price); food.FoodName = name; food.FoodDescription = "";
        var ingredient = SeedIngredient(stock); ingredient.Name = ingredientName + " " + Guid.NewGuid().ToString("N");
        ingredient.StockStatus = IngredientStockStatuses.Available; Db.SaveChanges();
        var size = SeedSize(food.FoodId, price); SeedRecipe(size.SizeId, (ingredient.IngredientId, 1m));
        return size.SizeId;
    }

    [Fact]
    public async Task ProseWithoutJsonFailsWithoutInventingReplacementDishes()
    {
        Dish("Gà rán", 68000m);
        var response = await new AiMenuAdvisorService(Db, new Fake("2 phần gà và 2 trà sữa"))
            .ConsultAsync(new() { PartySize = 4, Budget = 300000m });
        Assert.Equal("error", response.AiMode);
        Assert.Equal("invalid_selection", response.FallbackReason);
        Assert.Empty(response.Recommendations); Assert.Empty(response.SuggestedItems);
        Assert.DoesNotContain("2 phần gà", response.Answer);
    }

    private static string Payload(params int[] ids) => JsonSerializer.Serialize(new {
        recommendations = ids.Select(id => new { sizeId = id, reason = "Phù hợp sở thích món giòn bạn đã nêu." }) });

    [Fact]
    public async Task NaturalRestrictionWithoutQuickSelectionFiltersBeefAndReachesProvider()
    {
        Dish("Bò nướng", 95000m, ingredientName: "Thịt bò");
        var chicken = Dish("Gà hấp", 75000m, ingredientName: "Thịt gà");
        var fake = new Fake(Payload(chicken));
        var response = await new AiMenuAdvisorService(Db, fake).ConsultAsync(new() {
            Prompt = "Tôi có 3 người, nhưng tôi không ăn được thịt bò" });
        Assert.Equal("qwen", response.AiMode); Assert.Equal(3, response.ResolvedPartySize);
        Assert.Contains("bo", response.AppliedExclusions);
        using var sent = JsonDocument.Parse(fake.Messages.Last().Content);
        var catalog = sent.RootElement.GetProperty("catalog").EnumerateArray().ToList();
        Assert.Equal(chicken, Assert.Single(catalog).GetProperty("sizeId").GetInt32());
        Assert.DoesNotContain("chọn bộ lọc", response.Answer);
    }

    [Theory]
    [InlineData("Tôi không ăn được nấm nhé", "Nấm tươi", "nam")]
    [InlineData("Tôi bị dị ứng với mè", "Mè rang", "me")]
    [InlineData("Tôi kiêng thịt dê", "Thịt dê tươi", "de")]
    public async Task NaturalIngredientsOutsideQuickChoicesFilterActualRecipes(string prompt, string ingredient, string key)
    {
        Dish("Món đặc biệt", 55000m, ingredientName: ingredient);
        var chicken = Dish("Gà hấp", 75000m, ingredientName: "Thịt gà");
        var fake = new Fake(Payload(chicken));
        var response = await new AiMenuAdvisorService(Db, fake).ConsultAsync(new() { Prompt = prompt });
        Assert.Equal("qwen", response.AiMode); Assert.Contains(key, response.AppliedExclusions);
        using var sent = JsonDocument.Parse(fake.Messages.Last().Content);
        var dish = Assert.Single(sent.RootElement.GetProperty("catalog").EnumerateArray());
        Assert.Equal(chicken, dish.GetProperty("sizeId").GetInt32());
    }

    [Fact]
    public async Task NoQuickChoiceAndNoRestrictionSendsEntireOrderableCatalog()
    {
        var a = Dish("Gà hấp", 75000m); var b = Dish("Bò nướng", 95000m); var c = Dish("Rau hấp", 45000m);
        var fake = new Fake(Payload(a, b, c));
        var response = await new AiMenuAdvisorService(Db, fake).ConsultAsync(new() { Prompt = "Tôi có 3 người" });
        Assert.Equal("qwen", response.AiMode); Assert.Empty(response.AppliedExclusions);
        using var sent = JsonDocument.Parse(fake.Messages.Last().Content);
        Assert.Equal(new[] { a, b, c }, sent.RootElement.GetProperty("catalog").EnumerateArray().Select(x => x.GetProperty("sizeId").GetInt32()));
    }

    [Fact]
    public async Task RestrictionForIngredientAbsentFromMenuDoesNotPreventConsultation()
    {
        var chicken = Dish("Gà hấp", 75000m, ingredientName: "Thịt gà");
        var fake = new Fake(Payload(chicken));
        var response = await new AiMenuAdvisorService(Db, fake).ConsultAsync(new() { Prompt = "Tôi không ăn mè" });
        Assert.Equal("qwen", response.AiMode); Assert.Contains("me", response.AppliedExclusions);
        Assert.Equal(chicken, Assert.Single(response.Recommendations).SizeId);
    }

    [Fact]
    public async Task RecommendationsHaveReasonsAndCurrentPriceWithoutQuantitiesOrTotals()
    {
        var id = Dish("Gà rán", 68000m, stock: 1m);
        var response = await new AiMenuAdvisorService(Db, new Fake(Payload(id))).ConsultAsync(new() { PartySize = 4, Budget = 300000m });
        var dish = Assert.Single(response.Recommendations);
        Assert.Equal(68000m, dish.UnitPrice); Assert.Equal(id, dish.SizeId);
        Assert.Contains("món giòn", dish.Reason); Assert.Equal("recommendations", response.ResultFormat);
        var json = JsonSerializer.Serialize(dish);
        Assert.DoesNotContain("Quantity", json); Assert.DoesNotContain("LineTotal", json);
        Assert.Equal(0, response.ComboSubtotal); Assert.Null(response.MatchedPromotion);
        Assert.EndsWith(AiMenuAdvisorService.Disclaimer, response.Answer);
    }

    [Theory]
    [InlineData(30000, 68000)] [InlineData(300000, 310000)]
    public async Task BudgetIsReferenceAndDoesNotBuildOrClampACombo(int budget, int price)
    {
        var id = Dish("Gà rán", price);
        var response = await new AiMenuAdvisorService(Db, new Fake(Payload(id)))
            .ConsultAsync(new() { PartySize = 4, Budget = budget });
        Assert.Equal(price, Assert.Single(response.Recommendations).UnitPrice);
        Assert.Equal(budget, response.ResolvedBudget); Assert.Equal(0, response.EstimatedPayable);
        Assert.DoesNotContain("đủ cho", response.Answer);
    }

    [Fact]
    public async Task BeefRestrictionFiltersNamesAndUsesVietnamesePromptLabels()
    {
        Dish("Bún bò Huế", 45000m, ingredientName: "Bắp bò"); Dish("Phở Bò Tái Nạm", 45000m);
        var id = Dish("Gà rán", 68000m);
        var client = new Fake(Payload(id));
        var response = await new AiMenuAdvisorService(Db, client).ConsultAsync(new() { Prompt = "không ăn thịt bò", PartySize = 4 });
        Assert.Contains("bo", response.AppliedExclusions); Assert.Single(response.Recommendations);
        Assert.DoesNotContain(response.Recommendations, x => x.FoodName.Contains("bò", StringComparison.OrdinalIgnoreCase));
        var sent = System.Text.RegularExpressions.Regex.Unescape(client.Messages.Last().Content);
        Assert.Contains("thịt bò", sent); Assert.DoesNotContain("Bún bò Huế", sent);
    }

    [Fact]
    public async Task ProviderFailurePreservesReasonAndLatencyWithoutFallbackDishes()
    {
        Dish("Gà rán", 68000m);
        var response = await new AiMenuAdvisorService(Db, new Fake(string.Empty, "timeout"))
            .ConsultAsync(new() { PartySize = 4 });
        Assert.Equal("error", response.AiMode); Assert.Equal("timeout", response.FallbackReason);
        Assert.Equal(90000, response.LatencyMs); Assert.Empty(response.Recommendations);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task RechecksStockAndPriceAndRemovesUnavailableDishWithItsReason(bool allUnavailable)
    {
        var chicken = Dish("Gà rán", 68000m); var tea = Dish("Trà sen", 30000m, "Đồ uống");
        var fake = new Fake(Payload(chicken, tea), beforeReply: () => {
            var chickenRecipe = Db.Recipes.Single(x => x.SizeId == chicken);
            var ingredient = Db.RecipeIngredients.Single(x => x.RecipeId == chickenRecipe.RecipeId).IngredientId;
            Db.Inventories.Single(x => x.IngredientId == ingredient).Quanlity = 0;
            Db.FoodSizes.Single(x => x.SizeId == tea).SizePrice = 35000;
            if (allUnavailable) Db.FoodSizes.Single(x => x.SizeId == tea).IsActive = false;
            Db.SaveChanges();
        });
        var response = await new AiMenuAdvisorService(Db, fake).ConsultAsync(new());
        Assert.Equal("qwen", response.AiMode);
        Assert.DoesNotContain(response.Recommendations, x => x.SizeId == chicken);
        Assert.DoesNotContain("Gà rán", response.Answer);
        if (allUnavailable) {
            Assert.Empty(response.Recommendations); Assert.Equal("selected_items_unavailable", response.FallbackReason);
        } else {
            Assert.Equal(35000, Assert.Single(response.Recommendations).UnitPrice);
            Assert.Contains("Một số gợi ý vừa không còn phục vụ", response.Answer);
        }
    }

    [Fact]
    public async Task SizesCheckedIndependentlyAndSharedIngredientsAreNotReserved()
    {
        var a = Dish("Gà giòn", 68000m, stock: 1m);
        var food = Db.FoodSizes.Single(x => x.SizeId == a).FoodId;
        var large = SeedSize(food, 90000, isDefault: false, name: "L");
        var recipe = Db.Recipes.Single(x => x.SizeId == a);
        var ingredient = Db.RecipeIngredients.Single(x => x.RecipeId == recipe.RecipeId).IngredientId;
        SeedRecipe(large.SizeId, (ingredient, 2m));
        var b = Dish("Gà hấp", 75000m);
        var bRecipe = Db.Recipes.Single(x => x.SizeId == b);
        Db.RecipeIngredients.Single(x => x.RecipeId == bRecipe.RecipeId).Quanlity = 1;
        // Một công thức khác cũng dùng nguyên liệu cuối cùng, vẫn là lựa chọn độc lập.
        Db.RecipeIngredients.Add(new() { RecipeId = bRecipe.RecipeId, IngredientId = ingredient, Quanlity = 1 }); Db.SaveChanges();
        var client = new Fake(Payload(a, b));
        var response = await new AiMenuAdvisorService(Db, client).ConsultAsync(new());
        Assert.Equal(2, response.Recommendations.Count);
        using var prompt = JsonDocument.Parse(client.Messages.Last().Content);
        Assert.DoesNotContain(prompt.RootElement.GetProperty("catalog").EnumerateArray(), x => x.GetProperty("sizeId").GetInt32() == large.SizeId);
        Assert.Equal(1, Db.Inventories.Single(x => x.IngredientId == ingredient).Quanlity);
    }

    [Theory]
    [InlineData("{\"recommendations\":[{\"sizeId\":9999,\"reason\":\"Lạ\"}]}")]
    [InlineData("{\"recommendations\":[{\"sizeId\":1,\"reason\":\"\"}]}")]
    [InlineData("{\"recommendations\":[{\"sizeId\":1,\"quantity\":1,\"reason\":\"Sai schema\"}]}")]
    [InlineData("{\"recommendations\":[")]
    public async Task InvalidSelectionsNeverProduceReplacementDishes(string payload)
    {
        Dish("Gà rán", 68000m);
        var response = await new AiMenuAdvisorService(Db, new Fake(payload)).ConsultAsync(new());
        Assert.Equal("error", response.AiMode); Assert.Empty(response.Recommendations);
    }

    [Fact]
    public void DuplicateAndUnknownIdsCannotEnterValidatedSelection()
    {
        var result = MenuRecommendationValidator.Parse(Payload(1, 999, 1), new HashSet<int> { 1 });
        Assert.Equal(1, Assert.Single(result!).SizeId);
    }

    [Fact]
    public async Task NoCandidatesDoesNotCallProviderOrDropFilters()
    {
        Dish("Bò nướng", 68000m, ingredientName: "Thịt bò");
        var fake = new Fake("");
        var response = await new AiMenuAdvisorService(Db, fake).ConsultAsync(new() { ExcludedAllergens = ["bo"] });
        Assert.Empty(fake.Messages); Assert.Empty(response.Recommendations);
        Assert.Equal("local", response.AiMode); Assert.Equal("no_orderable_menu", response.FallbackReason);
        Assert.Contains("bo", response.AppliedExclusions);
    }

    private sealed class Fake(string content, string? errorReason = null, Action? beforeReply = null) : IQwenOpenAiClient
    {
        public IReadOnlyList<QwenChatMessage> Messages { get; private set; } = [];
        public Task<QwenChatResult> ChatAsync(IReadOnlyList<QwenChatMessage> messages, double temperature = 0.2, int maxTokens = 900, CancellationToken ct = default)
        { Messages = messages; beforeReply?.Invoke(); return Task.FromResult(new QwenChatResult(errorReason == null, content, "test-model", errorReason == null ? 0 : 90000, errorReason)); }
        public Task<QwenChatResult> StreamChatAsync(IReadOnlyList<QwenChatMessage> messages, Func<string, ValueTask> onDelta, Func<string, ValueTask>? onStatus = null, double temperature = 0.2, int maxTokens = 900, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<QwenPingResult> PingAndListModelsAsync(string? candidateBaseUrl = null, string? candidateApiKey = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
