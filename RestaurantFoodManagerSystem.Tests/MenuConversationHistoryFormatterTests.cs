using System.Text.Json;
using RestaurantFoodManagerSystem.Application.DTO.Ai;
using RestaurantFoodManagerSystem.Application.Services.Ai;
using Xunit;

namespace RestaurantFoodManagerSystem.Tests;

public sealed class MenuConversationHistoryFormatterTests
{
    [Fact]
    public void ConvertsLegacyComboToIdsWithoutQuantitiesProseOrOldPrices()
    {
        var turn = new ConversationTurnDto { Role = "assistant", Content = "Văn xuôi hiển thị cho khách",
            ResponsePayloadJson = JsonSerializer.Serialize(new MenuConsultResponse
            {
                SuggestedItems = [new() { SizeId = 7, Quantity = 2, UnitPrice = 30000, FoodName = "Trà sữa" }]
            }, AiConversationService.JsonOptions) };
        using var parsed = JsonDocument.Parse(MenuConversationHistoryFormatter.FormatAssistant(turn));
        var item = Assert.Single(parsed.RootElement.GetProperty("recommendations").EnumerateArray());
        Assert.Equal(7, item.GetProperty("sizeId").GetInt32());
        Assert.False(item.TryGetProperty("quantity", out _));
        Assert.False(item.TryGetProperty("unitPrice", out _));
        Assert.False(parsed.RootElement.TryGetProperty("advice", out _));
        Assert.Equal("Văn xuôi hiển thị cho khách", turn.Content);
    }

    [Fact]
    public void ClarificationWithoutComboIsStillRepresentedAsJson()
    {
        using var parsed = JsonDocument.Parse(MenuConversationHistoryFormatter.FormatAssistant(new() { Content = "Cần làm rõ" }));
        Assert.Empty(parsed.RootElement.GetProperty("recommendations").EnumerateArray());
        Assert.False(parsed.RootElement.TryGetProperty("advice", out _));
    }
}
