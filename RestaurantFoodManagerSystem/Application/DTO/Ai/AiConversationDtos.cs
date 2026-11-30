using System.Text.Json.Serialization;

namespace RestaurantFoodManagerSystem.Application.DTO.Ai;

public abstract class AiConversationRequest
{
    public Guid ConversationId { get; set; }
    public Guid ClientRequestId { get; set; }
    // Chỉ do server nạp từ DB; dữ liệu history do client gửi bị bỏ qua.
    [JsonIgnore]
    public List<ConversationTurnDto>? History { get; set; }
}

public sealed class CreateAiConversationRequest
{
    public string Type { get; set; } = "MenuConsult";
}

public sealed record AiConversationSummary(Guid Id, string Type, string Title, DateTime UpdatedAtUtc, bool IsProcessing);

public sealed record AiConversationPage<T>(IReadOnlyList<T> Items, bool HasMore);

public sealed record AiConversationDetails(
    Guid Id, string Type, string? ContextStateJson,
    IReadOnlyList<AiConversationMessage> Messages, bool HasMore);

public sealed class MenuConversationState
{
    public int PartySize { get; set; } = 2;
    public decimal? Budget { get; set; }
    public List<string> ExcludedAllergens { get; set; } = [];
    public List<string> Preferences { get; set; } = [];
    public string? UnresolvedRestriction { get; set; }
}
