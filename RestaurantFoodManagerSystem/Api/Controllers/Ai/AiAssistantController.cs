using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using RestaurantFoodManagerSystem.Application.DTO.Ai;
using RestaurantFoodManagerSystem.Application.Services.Ai;
using RestaurantFoodManagerSystem.Infrastructure.Ai;
using RestaurantFoodManagerSystem.Infrastructure.Auth;

namespace RestaurantFoodManagerSystem.Api.Controllers.Ai;

[ApiController]
[Route("api/ai")]
public sealed class AiAssistantController : ControllerBase
{
    private const int MenuConsultRateLimitPerMinute = 20;

    private readonly AiRuntimeConfigStore _configStore;
    private readonly IQwenOpenAiClient _qwenClient;
    private readonly AiAdminAnalyticsService _adminAnalytics;
    private readonly AiMenuAdvisorService _menuAdvisor;
    private readonly IMemoryCache _cache;
    private readonly AiConversationService _conversations;
    private readonly AiConversationIdentity _identity;
    private readonly ILogger<AiAssistantController> _logger;

    public AiAssistantController(
        AiRuntimeConfigStore configStore,
        IQwenOpenAiClient qwenClient,
        AiAdminAnalyticsService adminAnalytics,
        AiMenuAdvisorService menuAdvisor,
        IMemoryCache cache,
        AiConversationService conversations,
        AiConversationIdentity identity,
        ILogger<AiAssistantController> logger)
    {
        _configStore = configStore;
        _qwenClient = qwenClient;
        _adminAnalytics = adminAnalytics;
        _menuAdvisor = menuAdvisor;
        _cache = cache;
        _conversations = conversations;
        _identity = identity;
        _logger = logger;
    }

    [HttpGet("config")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public ActionResult<AiConfigResponse> GetConfig()
    {
        return Ok(MapConfigResponse(_configStore.GetSnapshot()));
    }

    [HttpPut("config")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public ActionResult<AiConfigResponse> UpdateConfig([FromBody] UpdateAiConfigRequest request)
    {
        var updated = _configStore.Update(
            request.BaseUrl,
            request.Model,
            request.ApiKey,
            request.ClearApiKey);
        return Ok(MapConfigResponse(updated));
    }

    [HttpPost("config/ping")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<PingAiConfigResponse>> PingConfig(
        [FromBody] PingAiConfigRequest? request,
        CancellationToken ct = default)
    {
        var ping = await _qwenClient.PingAndListModelsAsync(
            request?.BaseUrl,
            request?.ApiKey,
            ct);

        return Ok(new PingAiConfigResponse
        {
            Reachable = ping.Reachable,
            NormalizedBaseUrl = ping.NormalizedBaseUrl,
            ActiveModel = ping.ActiveModel,
            AvailableModels = ping.AvailableModels,
            LatencyMs = ping.LatencyMs,
            Message = ping.Message
        });
    }

    private static readonly JsonSerializerOptions SseJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [HttpPost("guest-session")]
    [AllowAnonymous]
    public async Task<IActionResult> GuestSession(CancellationToken ct)
    {
        if (!TryAcquirePublicMenuSlot()) return TooManyRequests();
        await _identity.ResolveAsync(createGuest: true, ct);
        return Ok(new { ready = true });
    }

    [HttpPost("conversations")]
    [AllowAnonymous]
    public async Task<IActionResult> CreateConversation([FromBody] CreateAiConversationRequest request, CancellationToken ct)
    {
        if (!TryAcquirePublicMenuSlot()) return TooManyRequests();
        var actor = await _identity.ResolveAsync(createGuest: false, ct);
        return Ok(await _conversations.CreateAsync(request.Type, actor, ct));
    }

    [HttpGet("conversations")]
    [AllowAnonymous]
    public async Task<IActionResult> ListConversations(string type = "MenuConsult", int page = 1, CancellationToken ct = default)
    {
        var actor = await _identity.ResolveAsync(createGuest: false, ct);
        return Ok(await _conversations.ListAsync(actor, type, page, ct));
    }

    [HttpGet("conversations/{id:guid}/messages")]
    [AllowAnonymous]
    public async Task<IActionResult> ConversationMessages(Guid id, long? beforeTurn, CancellationToken ct)
    {
        var actor = await _identity.ResolveAsync(createGuest: false, ct);
        return Ok(await _conversations.DetailsAsync(id, actor, beforeTurn, ct));
    }

    [HttpPost("admin/analyze")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public Task<IActionResult> AnalyzeForAdmin(
        [FromBody] AdminAnalyzeRequest request,
        CancellationToken ct = default)
    {
        return RunTurnAsync(request, request.Prompt, "AdminAnalytics", false,
            async token => await _adminAnalytics.AnalyzeAsync(request, token), ct);
    }

    [HttpPost("admin/analyze/stream")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public Task<IActionResult> StreamAnalyzeForAdmin(
        [FromBody] AdminAnalyzeRequest request,
        CancellationToken ct = default)
    {
        return RunTurnAsync(request, request.Prompt, "AdminAnalytics", true,
            async token => await _adminAnalytics.StreamAnalyzeAsync(request,
                (name, payload) => WriteSseEventAsync(name, payload, token), token), ct);
    }

    [HttpPost("menu/consult")]
    [AllowAnonymous]
    public Task<IActionResult> ConsultMenu(
        [FromBody] MenuConsultRequest? request,
        CancellationToken ct = default)
    {
        var safe = request ?? new MenuConsultRequest();
        return RunTurnAsync(safe, safe.Prompt, "MenuConsult", false,
            async token => await _menuAdvisor.ConsultAsync(safe, token), ct);
    }

    [HttpPost("menu/consult/stream")]
    [AllowAnonymous]
    public Task<IActionResult> StreamConsultMenu(
        [FromBody] MenuConsultRequest? request,
        CancellationToken ct = default)
    {
        var safeReq = request ?? new MenuConsultRequest();
        return RunTurnAsync(safeReq, safeReq.Prompt, "MenuConsult", true,
            async token => await _menuAdvisor.ConsultAsync(safeReq, token), ct);
    }

    private IActionResult TooManyRequests() => StatusCode(429,
        new { message = "Bạn đang gửi yêu cầu tư vấn quá nhanh. Vui lòng đợi khoảng 1 phút rồi thử lại." });

    private async Task<IActionResult> RunTurnAsync(AiConversationRequest request, string prompt,
        string type, bool stream, Func<CancellationToken, Task<object>> execute, CancellationToken ct)
    {
        prompt ??= string.Empty;
        if (prompt.Length > (type == "MenuConsult" ? 1000 : 1500)
            || (type == "AdminAnalytics" && string.IsNullOrWhiteSpace(prompt)))
            throw new ArgumentException("Nội dung câu hỏi trống hoặc vượt giới hạn cho phép.");
        if (request is MenuConsultRequest menu && (menu.PartySize is < 1 or > 30 || menu.Budget is < 0
            || menu.ExcludedAllergens?.Count > 20 || menu.Preferences?.Count > 20
            || menu.ExcludedAllergens?.Any(x => x == null || x.Length > 100) == true
            || menu.Preferences?.Any(x => x == null || x.Length > 100) == true))
            throw new ArgumentException("Số khách, ngân sách hoặc bộ lọc không hợp lệ.");
        if (!TryAcquirePublicMenuSlot()) return TooManyRequests();
        var actor = await _identity.ResolveAsync(createGuest: false, ct);
        var turn = await _conversations.BeginAsync(request,
            string.IsNullOrWhiteSpace(prompt) ? "Gợi ý thực đơn theo bộ lọc hiện tại." : prompt, type, actor, ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(AiConversationService.TurnTimeoutSeconds));
        try
        {
            object result;
            if (turn.ReplayJson != null)
            {
                result = JsonSerializer.Deserialize<JsonElement>(turn.ReplayJson);
            }
            else
            {
                await _conversations.ApplyStateAsync(turn, request, deadline.Token);
                if (stream)
                {
                    PrepareSseResponse();
                    await WriteSseEventAsync("status", new { message = type == "MenuConsult" ? "Đang tìm món phù hợp…" : "Đang kiểm tra dữ liệu và phân tích với AI…" }, ct);
                }
                result = await execute(deadline.Token);
                var answer = result switch
                {
                    MenuConsultResponse value => SetMenuIds(value, turn),
                    AdminAnalyzeResponse value => SetAdminIds(value, turn),
                    _ => throw new InvalidOperationException("Kết quả AI không hợp lệ.")
                };
                await _conversations.CompleteAsync(turn, request.ClientRequestId, result, answer, deadline.Token);
            }
            if (!stream) return Ok(result);
            if (!Response.HasStarted) PrepareSseResponse();
            await WriteSseEventAsync("meta", result, ct);
            var responseJson = JsonSerializer.SerializeToElement(result, result.GetType(), SseJsonOptions);
            if (type == "AdminAnalytics" && turn.ReplayJson != null && responseJson.TryGetProperty("answer", out var text))
                await WriteSseEventAsync("delta", new { text = text.GetString() }, ct);
            await WriteSseEventAsync("done", result, ct);
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            if (turn.ReplayJson == null)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await _conversations.FailAsync(turn, request.ClientRequestId, cleanup.Token); }
                catch (Exception cleanupError) { _logger.LogError(cleanupError, "Không thể đóng lượt AI {MessageId}", turn.Assistant.Id); }
            }
            if (!Response.HasStarted) throw;
            _logger.LogWarning(ex, "Lượt AI {MessageId} không hoàn tất", turn.Assistant.Id);
            if (!ct.IsCancellationRequested)
                await WriteSseEventAsync("error", new { message = "Chưa thể hoàn tất câu trả lời. Hãy tải lại hội thoại trước khi gửi lại." }, ct);
            return new EmptyResult();
        }
    }

    private static string SetMenuIds(MenuConsultResponse value, AiConversationTurn turn)
    {
        value.ConversationId = turn.Conversation.Id; value.MessageId = turn.Assistant.Id; value.TurnNumber = turn.Assistant.TurnNumber;
        return value.Answer;
    }

    private static string SetAdminIds(AdminAnalyzeResponse value, AiConversationTurn turn)
    {
        value.ConversationId = turn.Conversation.Id; value.MessageId = turn.Assistant.Id; value.TurnNumber = turn.Assistant.TurnNumber;
        return value.Answer;
    }

    private void PrepareSseResponse()
    {
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "text/event-stream; charset=utf-8";
        Response.Headers.CacheControl = "no-cache, no-store";
        Response.Headers.Pragma = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";
    }

    private async ValueTask WriteSseEventAsync(string eventName, object payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload, SseJsonOptions);
        var frame = $"event: {eventName}\ndata: {json}\n\n";
        var bytes = Encoding.UTF8.GetBytes(frame);
        await Response.Body.WriteAsync(bytes, ct);
        await Response.Body.FlushAsync(ct);
    }

    private bool TryAcquirePublicMenuSlot()
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "local";
        var bucket = DateTime.UtcNow.ToString("yyyyMMddHHmm");
        var key = $"ai:menu:rl:{ip}:{bucket}";

        var current = _cache.GetOrCreate(key, entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
            return new RateCounter();
        })!;

        var count = Interlocked.Increment(ref current.Count);
        return count <= MenuConsultRateLimitPerMinute;
    }

    private static AiConfigResponse MapConfigResponse(AiRuntimeSnapshot snapshot) =>
        new()
        {
            BaseUrl = snapshot.BaseUrl,
            Model = snapshot.Model,
            HasApiKey = !string.IsNullOrWhiteSpace(snapshot.ApiKey),
            MaskedApiKey = snapshot.GetMaskedApiKey(),
            Source = snapshot.Source,
            TimeoutSeconds = snapshot.TimeoutSeconds,
            MaxConcurrency = snapshot.MaxConcurrency,
            UpdatedAtUtc = snapshot.UpdatedAtUtc
        };

    private sealed class RateCounter
    {
        public int Count;
    }
}
