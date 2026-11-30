using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RestaurantFoodManagerSystem.Application.DTO.Ai;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;

namespace RestaurantFoodManagerSystem.Application.Services.Ai;

public sealed record AiConversationActor(int? UserId, Guid? GuestSessionId, bool IsAdmin = false);
public sealed record AiConversationTurn(AiConversation Conversation, AiConversationMessage Assistant,
    List<ConversationTurnDto> History, string? ReplayJson);

public sealed class AiConversationService(AppDbContext db)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public const int TurnTimeoutSeconds = 180;

    private IQueryable<AiConversation> Owned(AiConversationActor actor) => db.AiConversations.Where(x =>
        (actor.UserId != null && x.OwnerUserId == actor.UserId)
        || (actor.UserId == null && actor.GuestSessionId != null && x.GuestSessionId == actor.GuestSessionId));

    public async Task<AiConversation> GetOwnedAsync(Guid id, AiConversationActor actor, CancellationToken ct)
    {
        var conversation = await Owned(actor).SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Không tìm thấy hội thoại.");
        CheckType(conversation.Type, actor);
        return conversation;
    }

    private static void CheckType(string type, AiConversationActor actor)
    {
        if (type is not ("MenuConsult" or "AdminAnalytics")) throw new ArgumentException("Loại hội thoại không hợp lệ.");
        if (type == "AdminAnalytics" && (!actor.IsAdmin || actor.UserId == null))
            throw new UnauthorizedAccessException("Chỉ Admin được sử dụng hội thoại phân tích.");
    }

    public async Task<AiConversationSummary> CreateAsync(string type, AiConversationActor actor, CancellationToken ct)
    {
        CheckType(type, actor);
        if (actor.UserId == null && actor.GuestSessionId == null) throw new UnauthorizedAccessException("Chưa có phiên chat.");
        var now = DateTime.UtcNow;
        var conversation = new AiConversation { Id = Guid.NewGuid(), Type = type,
            OwnerUserId = actor.UserId, GuestSessionId = actor.UserId == null ? actor.GuestSessionId : null,
            CreatedAtUtc = now, UpdatedAtUtc = now };
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync(ct);
        return new(conversation.Id, type, "Hội thoại mới", now, false);
    }

    public async Task<AiConversationPage<AiConversationSummary>> ListAsync(
        AiConversationActor actor, string type, int page, CancellationToken ct)
    {
        CheckType(type, actor);
        if (page < 1 || page > 10000) throw new ArgumentException("Trang không hợp lệ.");
        var rows = await Owned(actor).AsNoTracking().Where(x => x.Type == type)
            .OrderByDescending(x => x.UpdatedAtUtc).ThenBy(x => x.Id).Skip((page - 1) * 20).Take(21)
            .Select(x => new AiConversationSummary(x.Id, x.Type,
                db.AiConversationMessages.Where(m => m.ConversationId == x.Id && m.MessageRole == "user")
                    .OrderBy(m => m.TurnNumber).Select(m => m.Content).FirstOrDefault() ?? "Hội thoại mới",
                x.UpdatedAtUtc, x.ActiveRequestId != null && x.ProcessingExpiresAtUtc > DateTime.UtcNow))
            .ToListAsync(ct);
        return new(rows.Take(20).Select(x => x with { Title = x.Title.Length > 70 ? x.Title[..70] + "…" : x.Title }).ToList(), rows.Count > 20);
    }

    public async Task<AiConversationDetails> DetailsAsync(Guid id, AiConversationActor actor, long? beforeTurn, CancellationToken ct)
    {
        var conversation = await GetOwnedAsync(id, actor, ct);
        await RecoverExpiredAsync(conversation, ct);
        var messages = await db.AiConversationMessages.AsNoTracking()
            .Where(x => x.ConversationId == id && (beforeTurn == null || x.TurnNumber < beforeTurn))
            .OrderByDescending(x => x.TurnNumber).ThenBy(x => x.MessageRole).Take(42).ToListAsync(ct);
        var turns = messages.Select(x => x.TurnNumber).Distinct().Take(20).ToHashSet();
        return new(id, conversation.Type, conversation.ContextStateJson,
            messages.Where(x => turns.Contains(x.TurnNumber)).OrderBy(x => x.TurnNumber)
                .ThenBy(x => x.MessageRole == "user" ? 0 : 1).ToList(), messages.Count > 40);
    }

    public async Task<AiConversationTurn> BeginAsync(AiConversationRequest request, string prompt,
        string expectedType, AiConversationActor actor, CancellationToken ct)
    {
        if (request.ConversationId == Guid.Empty || request.ClientRequestId == Guid.Empty)
            throw new ArgumentException("Thiếu ID hội thoại hoặc ID yêu cầu.");
        var conversation = await GetOwnedAsync(request.ConversationId, actor, ct);
        if (conversation.Type != expectedType) throw new ArgumentException("Hội thoại không đúng loại tư vấn.");
        await RecoverExpiredAsync(conversation, ct);
        var fingerprint = JsonSerializer.Serialize(new { request = (object)request,
            budgetSpecified = (request as MenuConsultRequest)?.BudgetSpecified }, JsonOptions);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
        var previous = await db.AiConversationMessages.SingleOrDefaultAsync(x => x.ConversationId == conversation.Id
            && x.ClientRequestId == request.ClientRequestId, ct);
        if (previous != null)
        {
            if (previous.RequestHash != hash) throw new InvalidOperationException("ID yêu cầu đã được dùng với nội dung khác.");
            var answer = await db.AiConversationMessages.SingleAsync(x => x.ConversationId == conversation.Id
                && x.TurnNumber == previous.TurnNumber && x.MessageRole == "assistant", ct);
            if (answer.Status != "Completed") throw new InvalidOperationException(answer.Status == "Processing"
                ? "Yêu cầu đang được xử lý. Vui lòng đợi rồi tải lại hội thoại."
                : "Yêu cầu trước đã thất bại. Vui lòng gửi lại với ID yêu cầu mới.");
            return new(conversation, answer, [], answer.ResponsePayloadJson);
        }
        if (conversation.ActiveRequestId != null) throw new InvalidOperationException("Hội thoại đang xử lý một câu hỏi khác.");
        var now = DateTime.UtcNow;
        var turnNumber = conversation.NextTurnNumber++;
        conversation.ActiveRequestId = request.ClientRequestId;
        conversation.ProcessingExpiresAtUtc = now.AddSeconds(TurnTimeoutSeconds + 15);
        conversation.UpdatedAtUtc = now;
        var assistant = new AiConversationMessage { Id = Guid.NewGuid(), ConversationId = conversation.Id,
            TurnNumber = turnNumber, MessageRole = "assistant", Status = "Processing", CreatedAtUtc = now };
        db.AiConversationMessages.AddRange(new AiConversationMessage { Id = Guid.NewGuid(), ConversationId = conversation.Id,
            TurnNumber = turnNumber, MessageRole = "user", SenderUserId = actor.UserId,
            ClientRequestId = request.ClientRequestId, RequestHash = hash, Content = prompt.Trim(),
            CreatedAtUtc = now, CompletedAtUtc = now }, assistant);
        await db.SaveChangesAsync(ct);
        var history = await db.AiConversationMessages.AsNoTracking()
            .Where(x => x.ConversationId == conversation.Id && x.TurnNumber < turnNumber).ToListAsync(ct);
        return new(conversation, assistant, ConversationWindowSelector.SelectRecentCompletedTurns(history), null);
    }

    public async Task ApplyStateAsync(AiConversationTurn turn, AiConversationRequest request, CancellationToken ct)
    {
        if (request is MenuConsultRequest menu)
        {
            var state = string.IsNullOrEmpty(turn.Conversation.ContextStateJson) ? new MenuConversationState()
                : JsonSerializer.Deserialize<MenuConversationState>(turn.Conversation.ContextStateJson, JsonOptions)!;
            var normalized = AiIntentParser.NormalizeSearchText(menu.Prompt);
            // Khôi phục yêu cầu từng bị parser cũ chặn; không bắt người dùng chọn chip để mở khóa.
            var restrictionPrompt = menu.ExcludedAllergens == null && state.UnresolvedRestriction != null
                ? $"khong an {state.UnresolvedRestriction}. {normalized}" : normalized;
            state.UnresolvedRestriction = null;
            if (menu.PartySize != null || HasPartySize(normalized))
                state.PartySize = AiMenuAdvisorService.ResolvePartySize(menu.PartySize, normalized);
            state.Budget = menu.BudgetSpecified ? menu.Budget
                : AiMenuAdvisorService.ResolveBudget(null, normalized) ?? state.Budget;
            // Form thay thế bộ lọc cũ; hạn chế khách nêu trong câu hiện tại vẫn luôn được áp dụng.
            state.ExcludedAllergens = AiMenuAdvisorService.ResolveExclusions(
                menu.ExcludedAllergens ?? state.ExcludedAllergens, restrictionPrompt);
            state.Preferences = menu.Preferences != null
                ? AiMenuAdvisorService.ResolvePreferences(menu.Preferences, string.Empty)
                : AiMenuAdvisorService.ResolvePreferences(state.Preferences, normalized);
            menu.PartySize = state.PartySize;
            menu.Budget = state.Budget;
            menu.ExcludedAllergens = state.ExcludedAllergens;
            menu.Preferences = state.Preferences;
            menu.ContextResolved = true;
            menu.UnresolvedRestriction = state.UnresolvedRestriction;
            turn.Conversation.ContextStateJson = JsonSerializer.Serialize(state, JsonOptions);
        }
        else if (request is AdminAnalyzeRequest admin)
        {
            var prior = string.IsNullOrEmpty(turn.Conversation.ContextStateJson) ? null
                : JsonSerializer.Deserialize<AdminAnalyzeRequest>(turn.Conversation.ContextStateJson, JsonOptions);
            admin.PeriodHint ??= prior?.PeriodHint;
            turn.Conversation.ContextStateJson = JsonSerializer.Serialize(new { admin.PeriodHint, admin.SliceHint }, JsonOptions);
        }
        request.History = turn.History;
        await db.SaveChangesAsync(ct);
    }

    private static bool HasPartySize(string text) => System.Text.RegularExpressions.Regex.IsMatch(text,
        @"\b\d{1,2}\s*(nguoi|khach|dua|ban be|thanh vien)\b|mot minh|1 minh|cap doi|hen ho");

    public async Task CompleteAsync(AiConversationTurn turn, Guid requestId, object payload, string answer, CancellationToken ct)
    {
        await db.Entry(turn.Conversation).ReloadAsync(ct);
        if (turn.Conversation.ActiveRequestId != requestId || turn.Conversation.ProcessingExpiresAtUtc <= DateTime.UtcNow)
            throw new InvalidOperationException("Lượt xử lý đã hết hạn; vui lòng tải lại hội thoại.");
        turn.Assistant.Content = answer;
        turn.Assistant.ResponsePayloadJson = JsonSerializer.Serialize(payload, payload.GetType(), JsonOptions);
        turn.Assistant.Status = payload is MenuConsultResponse { AiMode: "error" } ? "Failed" : "Completed";
        turn.Assistant.CompletedAtUtc = DateTime.UtcNow;
        turn.Conversation.UpdatedAtUtc = DateTime.UtcNow;
        turn.Conversation.ActiveRequestId = null;
        turn.Conversation.ProcessingExpiresAtUtc = null;
        await db.SaveChangesAsync(ct);
    }

    public async Task FailAsync(AiConversationTurn turn, Guid requestId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var conversation = await db.AiConversations.SingleAsync(x => x.Id == turn.Conversation.Id, ct);
        if (conversation.ActiveRequestId != requestId) return;
        var assistant = await db.AiConversationMessages.SingleAsync(x => x.Id == turn.Assistant.Id, ct);
        assistant.Status = "Failed";
        assistant.CompletedAtUtc = DateTime.UtcNow;
        conversation.ActiveRequestId = null;
        conversation.ProcessingExpiresAtUtc = null;
        await db.SaveChangesAsync(ct);
    }

    private async Task RecoverExpiredAsync(AiConversation conversation, CancellationToken ct)
    {
        if (conversation.ActiveRequestId == null || conversation.ProcessingExpiresAtUtc > DateTime.UtcNow) return;
        var pending = await db.AiConversationMessages.Where(x => x.ConversationId == conversation.Id && x.Status == "Processing").ToListAsync(ct);
        foreach (var message in pending) { message.Status = "Failed"; message.CompletedAtUtc = DateTime.UtcNow; }
        conversation.ActiveRequestId = null;
        conversation.ProcessingExpiresAtUtc = null;
        await db.SaveChangesAsync(ct);
    }
}
