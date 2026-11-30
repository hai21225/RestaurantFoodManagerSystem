using RestaurantFoodManagerSystem.Application.DTO.Ai;

namespace RestaurantFoodManagerSystem.Application.Services.Ai;

/// <summary>Sliding window theo lượt hoàn chỉnh, không theo số message. Không thực hiện I/O.</summary>
public static class ConversationWindowSelector
{
    public const int WindowSize = 3;

    public static List<ConversationTurnDto> SelectRecentCompletedTurns(
        IReadOnlyList<AiConversationMessage> history, int windowSize = WindowSize)
    {
        if (windowSize < 1) throw new ArgumentOutOfRangeException(nameof(windowSize));
        if (history.Select(x => x.ConversationId).Distinct().Skip(1).Any())
            throw new ArgumentException("Lịch sử phải thuộc đúng một hội thoại.", nameof(history));

        return history.GroupBy(x => x.TurnNumber)
            .Where(g => g.Count() == 2
                && g.All(x => x.Status == "Completed")
                && g.Count(x => x.MessageRole == "user") == 1
                && g.Count(x => x.MessageRole == "assistant") == 1)
            .OrderByDescending(g => g.Key).Take(windowSize).OrderBy(g => g.Key)
            .SelectMany(g => g.OrderBy(x => x.MessageRole == "user" ? 0 : 1))
            .Select(x => new ConversationTurnDto { Role = x.MessageRole, Content = x.Content, ResponsePayloadJson = x.ResponsePayloadJson })
            .ToList();
    }
}
