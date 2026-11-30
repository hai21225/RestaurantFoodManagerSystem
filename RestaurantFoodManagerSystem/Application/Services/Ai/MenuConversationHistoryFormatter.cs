using System.Text.Json;
using RestaurantFoodManagerSystem.Application.DTO.Ai;

namespace RestaurantFoodManagerSystem.Application.Services.Ai;

public static class MenuConversationHistoryFormatter
{
    public static string FormatAssistant(ConversationTurnDto turn)
    {
        var previous = turn.ResponsePayloadJson == null ? null
            : JsonSerializer.Deserialize<MenuConsultResponse>(turn.ResponsePayloadJson, AiConversationService.JsonOptions);
        // Không dạy model lặp lại combo, số lượng hoặc giá của snapshot cũ.
        var recommendations = previous?.ResultFormat == "recommendations"
            ? previous.Recommendations.Select(x => new { sizeId = x.SizeId, reason = x.Reason })
            : (previous?.SuggestedItems ?? []).Select(x => new { sizeId = x.SizeId, reason = x.Reason ?? "" });
        return JsonSerializer.Serialize(new { recommendations });
    }
}
