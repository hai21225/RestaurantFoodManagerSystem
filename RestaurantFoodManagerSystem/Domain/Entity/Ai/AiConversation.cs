public sealed class AiGuestSession
{
    public Guid Id { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
}

public sealed class AiConversation
{
    public Guid Id { get; set; }
    public string Type { get; set; } = "MenuConsult";
    public int? OwnerUserId { get; set; }
    public Guid? GuestSessionId { get; set; }
    public string? ContextStateJson { get; set; }
    public long NextTurnNumber { get; set; } = 1;
    public Guid? ActiveRequestId { get; set; }
    public DateTime? ProcessingExpiresAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

public sealed class AiConversationMessage
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public long TurnNumber { get; set; }
    public string MessageRole { get; set; } = "user";
    public int? SenderUserId { get; set; }
    public Guid? ClientRequestId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? RequestHash { get; set; }
    public string Content { get; set; } = string.Empty;
    public string Status { get; set; } = "Completed";
    public string? ResponsePayloadJson { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
}
