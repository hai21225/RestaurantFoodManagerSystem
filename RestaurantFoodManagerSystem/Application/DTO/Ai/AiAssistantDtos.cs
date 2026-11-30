namespace RestaurantFoodManagerSystem.Application.DTO.Ai;

public sealed class AiConfigResponse
{
    public string BaseUrl { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public bool HasApiKey { get; set; }
    public string MaskedApiKey { get; set; } = string.Empty;
    public string Source { get; set; } = "unconfigured";
    public int TimeoutSeconds { get; set; }
    public int MaxConcurrency { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
}

public sealed class UpdateAiConfigRequest
{
    public string? BaseUrl { get; set; }
    public string? Model { get; set; }
    public string? ApiKey { get; set; }
    public bool ClearApiKey { get; set; }
}

public sealed class PingAiConfigRequest
{
    public string? BaseUrl { get; set; }
    public string? ApiKey { get; set; }
}

public sealed class PingAiConfigResponse
{
    public bool Reachable { get; set; }
    public string NormalizedBaseUrl { get; set; } = string.Empty;
    public string ActiveModel { get; set; } = string.Empty;
    public IReadOnlyList<string> AvailableModels { get; set; } = [];
    public long LatencyMs { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class ConversationTurnDto
{
    public string Role { get; set; } = "user";
    public string Content { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ResponsePayloadJson { get; set; }
}

public sealed class AdminAnalyzeRequest : AiConversationRequest
{
    public string Prompt { get; set; } = string.Empty;
    public string? SliceHint { get; set; }
    public string? PeriodHint { get; set; }
}

public sealed class AiMetricCardDto
{
    public string Label { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string? Subtext { get; set; }
    public string Tone { get; set; } = "neutral"; // neutral | positive | warning | danger
}

public sealed class AiTableDto
{
    public string Title { get; set; } = string.Empty;
    public IReadOnlyList<string> Columns { get; set; } = [];
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; set; } = [];
}

public sealed class AdminAnalyzeResponse
{
    public Guid ConversationId { get; set; }
    public Guid MessageId { get; set; }
    public long TurnNumber { get; set; }
    public string Answer { get; set; } = string.Empty;
    public string AiMode { get; set; } = "fallback"; // qwen | fallback
    public string Model { get; set; } = string.Empty;
    public long LatencyMs { get; set; }
    public string? FallbackReason { get; set; }
    public IReadOnlyList<string> ResolvedSlices { get; set; } = [];
    public string PeriodLabel { get; set; } = string.Empty;
    public DateTime FromUtc { get; set; }
    public DateTime ToUtc { get; set; }
    public IReadOnlyList<AiMetricCardDto> Metrics { get; set; } = [];
    public IReadOnlyList<AiTableDto> Tables { get; set; } = [];
    public IReadOnlyList<string> SuggestedFollowUps { get; set; } = [];
}

public sealed class MenuConsultRequest : AiConversationRequest
{
    public string Prompt { get; set; } = string.Empty;
    public int? PartySize { get; set; }
    private decimal? _budget;
    public decimal? Budget { get => _budget; set { _budget = value; BudgetSpecified = true; } }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool BudgetSpecified { get; private set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ContextResolved { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? UnresolvedRestriction { get; set; }
    public List<string>? Preferences { get; set; }
    public List<string>? ExcludedAllergens { get; set; }
}

public sealed class SuggestedComboItemDto
{
    public int FoodId { get; set; }
    public string FoodName { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string? FoodImageUrl { get; set; }
    public int SizeId { get; set; }
    public string SizeName { get; set; } = string.Empty;
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public decimal LineTotal { get; set; }
    public string? Reason { get; set; }
}

public sealed class SuggestedPromotionDto
{
    public int PromotionId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string DiscountType { get; set; } = string.Empty;
    public decimal DiscountValue { get; set; }
    public decimal EstimatedDiscount { get; set; }
    public decimal MinimumOrderAmount { get; set; }
}

public sealed class MenuConsultResponse
{
    // Các snapshot cũ không có trường này, tiếp tục hiển thị theo định dạng combo.
    public string ResultFormat { get; set; } = "combo";
    public IReadOnlyList<MenuRecommendationDto> Recommendations { get; set; } = [];
    public Guid ConversationId { get; set; }
    public Guid MessageId { get; set; }
    public long TurnNumber { get; set; }
    public string Answer { get; set; } = string.Empty;
    public string AiMode { get; set; } = "fallback"; // qwen | fallback
    public string? FallbackReason { get; set; }
    public string Model { get; set; } = string.Empty;
    public long LatencyMs { get; set; }
    public int ResolvedPartySize { get; set; }
    public decimal? ResolvedBudget { get; set; }
    public IReadOnlyList<string> AppliedExclusions { get; set; } = [];
    public IReadOnlyList<SuggestedComboItemDto> SuggestedItems { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public decimal ComboSubtotal { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SuggestedPromotionDto? MatchedPromotion { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public decimal EstimatedPayable { get; set; }
    public IReadOnlyList<string> SuggestedFollowUps { get; set; } = [];
}

public sealed class MenuRecommendationDto
{
    public int FoodId { get; set; }
    public string FoodName { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string? FoodImageUrl { get; set; }
    public int SizeId { get; set; }
    public string SizeName { get; set; } = string.Empty;
    public decimal UnitPrice { get; set; }
    public string Reason { get; set; } = string.Empty;
}
