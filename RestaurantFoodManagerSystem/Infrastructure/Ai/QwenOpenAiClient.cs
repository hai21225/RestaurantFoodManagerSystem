using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace RestaurantFoodManagerSystem.Infrastructure.Ai;

public sealed record QwenChatMessage(string Role, string Content);

public sealed record QwenChatResult(
    bool Success,
    string Content,
    string Model,
    long LatencyMs,
    string? ErrorReason = null);

public sealed record QwenPingResult(
    bool Reachable,
    string NormalizedBaseUrl,
    string ActiveModel,
    IReadOnlyList<string> AvailableModels,
    long LatencyMs,
    string Message);

public interface IQwenOpenAiClient
{
    Task<QwenChatResult> ChatAsync(
        IReadOnlyList<QwenChatMessage> messages,
        double temperature = 0.2,
        int maxTokens = 900,
        CancellationToken ct = default);

    Task<QwenChatResult> StreamChatAsync(
        IReadOnlyList<QwenChatMessage> messages,
        Func<string, ValueTask> onDelta,
        Func<string, ValueTask>? onStatus = null,
        double temperature = 0.2,
        int maxTokens = 900,
        CancellationToken ct = default);

    Task<QwenPingResult> PingAndListModelsAsync(
        string? candidateBaseUrl = null,
        string? candidateApiKey = null,
        CancellationToken ct = default);
}

/// <summary>
/// Client gọi Qwen chạy trên Kaggle (vLLM / Ollama / SGLang / FastAPI) qua ngrok.
/// Hỗ trợ cả chế độ thường lẫn SSE streaming (<c>stream: true</c>), tích hợp header
/// <c>ngrok-skip-browser-warning</c>, giới hạn đồng thời <see cref="SemaphoreSlim"/>
/// và bộ lọc trực tuyến cho thẻ suy luận <c>&lt;think&gt;...&lt;/think&gt;</c>.
/// </summary>
public sealed partial class QwenOpenAiClient : IQwenOpenAiClient
{
    public const string HttpClientName = "QwenAi";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AiRuntimeConfigStore _configStore;
    private readonly ILogger<QwenOpenAiClient> _logger;
    private readonly SemaphoreSlim _concurrencyGate;

    public QwenOpenAiClient(
        IHttpClientFactory httpClientFactory,
        AiRuntimeConfigStore configStore,
        ILogger<QwenOpenAiClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configStore = configStore;
        _logger = logger;
        var initial = configStore.GetSnapshot();
        _concurrencyGate = new SemaphoreSlim(initial.MaxConcurrency, initial.MaxConcurrency);
    }

    public async Task<QwenPingResult> PingAndListModelsAsync(
        string? candidateBaseUrl = null,
        string? candidateApiKey = null,
        CancellationToken ct = default)
    {
        var snapshot = _configStore.GetSnapshot();
        var baseUrl = candidateBaseUrl is not null
            ? AiRuntimeConfigStore.ValidateAndNormalizeBaseUrl(candidateBaseUrl)
            : snapshot.BaseUrl;

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return new QwenPingResult(
                false,
                string.Empty,
                snapshot.Model,
                [],
                0,
                "Chưa cấu hình URL kết nối Qwen (ngrok). Hệ thống đang dùng chế độ phân tích nội bộ C#.");
        }

        var apiKey = candidateApiKey is not null ? candidateApiKey.Trim() : snapshot.ApiKey;
        var sw = Stopwatch.StartNew();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Min(snapshot.TimeoutSeconds, 12)));

        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var req = CreateRequest(HttpMethod.Get, $"{baseUrl}/v1/models", apiKey, acceptSse: false);
            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            var body = await res.Content.ReadAsStringAsync(timeoutCts.Token);
            sw.Stop();

            if (!res.IsSuccessStatusCode)
            {
                return new QwenPingResult(
                    false,
                    baseUrl,
                    snapshot.Model,
                    [],
                    sw.ElapsedMilliseconds,
                    $"Máy chủ AI trả về mã {(int)res.StatusCode}. Kiểm tra lại notebook Kaggle hoặc tunnel ngrok.");
            }

            var models = ParseModelIds(body);
            var selectedModel = models.Count > 0 && !models.Contains(snapshot.Model, StringComparer.OrdinalIgnoreCase)
                ? models[0]
                : snapshot.Model;

            return new QwenPingResult(
                true,
                baseUrl,
                selectedModel,
                models,
                sw.ElapsedMilliseconds,
                models.Count > 0
                    ? $"Kết nối thành công ({sw.ElapsedMilliseconds} ms). Phát hiện {models.Count} model."
                    : $"Kết nối thành công ({sw.ElapsedMilliseconds} ms).");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            return new QwenPingResult(
                false,
                baseUrl,
                snapshot.Model,
                [],
                sw.ElapsedMilliseconds,
                "Quá thời gian chờ phản hồi từ Kaggle/ngrok.");
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogWarning(ex, "Ping Qwen tại {BaseUrl} thất bại", baseUrl);
            return new QwenPingResult(
                false,
                baseUrl,
                snapshot.Model,
                [],
                sw.ElapsedMilliseconds,
                "Không thể kết nối tới link ngrok. Hãy kiểm tra session Kaggle đang chạy.");
        }
    }

    public async Task<QwenChatResult> ChatAsync(
        IReadOnlyList<QwenChatMessage> messages,
        double temperature = 0.2,
        int maxTokens = 900,
        CancellationToken ct = default)
    {
        var snapshot = _configStore.GetSnapshot();
        if (!snapshot.IsConfigured)
        {
            return new QwenChatResult(false, string.Empty, snapshot.Model, 0, "unconfigured");
        }

        var waitTimeout = TimeSpan.FromSeconds(Math.Min(10, snapshot.TimeoutSeconds));
        if (!await _concurrencyGate.WaitAsync(waitTimeout, ct))
        {
            return new QwenChatResult(false, string.Empty, snapshot.Model, 0, "busy");
        }

        var sw = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(snapshot.TimeoutSeconds));

            var payload = new
            {
                model = snapshot.Model,
                messages = messages.Select(m => new { role = m.Role, content = m.Content }),
                temperature,
                max_tokens = maxTokens,
                stream = false
            };

            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var req = CreateRequest(HttpMethod.Post, $"{snapshot.BaseUrl}/v1/chat/completions", snapshot.ApiKey, acceptSse: false);
            req.Content = new StringContent(
                JsonSerializer.Serialize(payload, JsonOptions),
                Encoding.UTF8,
                "application/json");

            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            var body = await res.Content.ReadAsStringAsync(timeoutCts.Token);
            sw.Stop();

            if (!res.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Qwen /v1/chat/completions trả mã {StatusCode} sau {ElapsedMs}ms",
                    (int)res.StatusCode,
                    sw.ElapsedMilliseconds);
                return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, $"http_{(int)res.StatusCode}");
            }

            if (IsTruncated(body))
                return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, "incomplete_response");
            var content = ExtractChatContent(body);
            if (string.IsNullOrWhiteSpace(content))
            {
                return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, "empty_response");
            }

            return new QwenChatResult(true, content, snapshot.Model, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            _logger.LogWarning("Qwen timeout sau {ElapsedMs}ms", sw.ElapsedMilliseconds);
            return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, "timeout");
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogWarning(ex, "Lỗi gọi Qwen tại {BaseUrl}", snapshot.BaseUrl);
            return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, "network_error");
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    public async Task<QwenChatResult> StreamChatAsync(
        IReadOnlyList<QwenChatMessage> messages,
        Func<string, ValueTask> onDelta,
        Func<string, ValueTask>? onStatus = null,
        double temperature = 0.2,
        int maxTokens = 900,
        CancellationToken ct = default)
    {
        var snapshot = _configStore.GetSnapshot();
        if (!snapshot.IsConfigured)
        {
            return new QwenChatResult(false, string.Empty, snapshot.Model, 0, "unconfigured");
        }

        var waitTimeout = TimeSpan.FromSeconds(Math.Min(10, snapshot.TimeoutSeconds));
        if (!await _concurrencyGate.WaitAsync(waitTimeout, ct))
        {
            return new QwenChatResult(false, string.Empty, snapshot.Model, 0, "busy");
        }

        var sw = Stopwatch.StartNew();
        var fullVisible = new StringBuilder();
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(TimeSpan.FromSeconds(snapshot.TimeoutSeconds));

            var payload = new
            {
                model = snapshot.Model,
                messages = messages.Select(m => new { role = m.Role, content = m.Content }),
                temperature,
                max_tokens = maxTokens,
                stream = true
            };

            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var req = CreateRequest(HttpMethod.Post, $"{snapshot.BaseUrl}/v1/chat/completions", snapshot.ApiKey, acceptSse: true);
            req.Content = new StringContent(
                JsonSerializer.Serialize(payload, JsonOptions),
                Encoding.UTF8,
                "application/json");

            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, connectCts.Token);
            if (!res.IsSuccessStatusCode)
            {
                sw.Stop();
                _logger.LogWarning(
                    "Qwen stream /v1/chat/completions trả mã {StatusCode} sau {ElapsedMs}ms",
                    (int)res.StatusCode,
                    sw.ElapsedMilliseconds);
                return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, $"http_{(int)res.StatusCode}");
            }

            var mediaType = res.Content.Headers.ContentType?.MediaType ?? string.Empty;
            // Tương thích cả trường hợp server FastAPI tự viết trả JSON thường dù client gửi stream=true
            if (!mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase))
            {
                var body = await res.Content.ReadAsStringAsync(connectCts.Token);
                sw.Stop();
                if (IsTruncated(body))
                    return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, "incomplete_response");
                var single = ExtractChatContent(body);
                if (string.IsNullOrWhiteSpace(single))
                {
                    return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, "empty_response");
                }

                await onDelta(single);
                return new QwenChatResult(true, single, snapshot.Model, sw.ElapsedMilliseconds);
            }

            await using var stream = await res.Content.ReadAsStreamAsync(connectCts.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            var thinkFilter = new StreamingThinkFilter();
            var notifiedThinking = false;
            var finished = false;

            while (!ct.IsCancellationRequested)
            {
                using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readTimeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(20, snapshot.TimeoutSeconds)));

                var line = await reader.ReadLineAsync(readTimeoutCts.Token);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line) || line.StartsWith(':'))
                {
                    continue;
                }

                if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var data = line[5..].Trim();
                if (data == "[DONE]")
                {
                    finished = true;
                    break;
                }
                if (IsTruncated(data))
                    return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, "incomplete_response");

                var tokenPiece = ExtractStreamDelta(data, out var isReasoningToken);
                if (isReasoningToken && !notifiedThinking && onStatus is not null)
                {
                    notifiedThinking = true;
                    await onStatus("AI đang suy luận trên dữ liệu…");
                }

                if (string.IsNullOrEmpty(tokenPiece))
                {
                    continue;
                }

                var visibleChunk = thinkFilter.Push(tokenPiece, out var insideThink);
                if (insideThink && !notifiedThinking && onStatus is not null)
                {
                    notifiedThinking = true;
                    await onStatus("AI đang suy luận trên dữ liệu…");
                }

                if (!string.IsNullOrEmpty(visibleChunk))
                {
                    fullVisible.Append(visibleChunk);
                    await onDelta(visibleChunk);
                }
            }

            var tail = thinkFilter.Flush();
            if (!string.IsNullOrEmpty(tail))
            {
                fullVisible.Append(tail);
                await onDelta(tail);
            }

            sw.Stop();
            if (!finished)
                return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, "incomplete_response");
            var finalContent = fullVisible.ToString().Trim();
            if (string.IsNullOrWhiteSpace(finalContent))
            {
                return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, "empty_response");
            }

            return new QwenChatResult(true, finalContent, snapshot.Model, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            _logger.LogWarning("Qwen stream timeout sau {ElapsedMs}ms", sw.ElapsedMilliseconds);
            return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, "timeout");
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogWarning(ex, "Lỗi stream Qwen tại {BaseUrl}", snapshot.BaseUrl);
            return new QwenChatResult(false, string.Empty, snapshot.Model, sw.ElapsedMilliseconds, "network_error");
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string apiKey, bool acceptSse)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("ngrok-skip-browser-warning", "true");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(acceptSse ? "text/event-stream" : "application/json"));
        if (acceptSse)
        {
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json", 0.9));
        }

        req.Headers.UserAgent.ParseAdd("SaharaRestaurantAiClient/1.0");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }

        return req;
    }

    private static List<string> ParseModelIds(string json)
    {
        var list = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String)
                    {
                        var id = idProp.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(id) && !list.Contains(id, StringComparer.OrdinalIgnoreCase))
                        {
                            list.Add(id);
                        }
                    }
                }
            }
        }
        catch
        {
            // Một số server tự viết trả text/json tuỳ biến ở /v1/models ⇒ vẫn tính là ping sống.
        }

        return list;
    }

    private static bool IsTruncated(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("choices", out var choices)
            && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0
            && choices[0].TryGetProperty("finish_reason", out var reason)
            && reason.ValueKind == JsonValueKind.String
            && reason.GetString() is "length" or "content_filter";
    }

    private static string ExtractChatContent(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("choices", out var choices) &&
            choices.ValueKind == JsonValueKind.Array &&
            choices.GetArrayLength() > 0)
        {
            var first = choices[0];
            if (first.TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var contentProp) &&
                contentProp.ValueKind == JsonValueKind.String)
            {
                return StripThinkingBlocks(contentProp.GetString() ?? string.Empty);
            }
        }

        return string.Empty;
    }

    private static string ExtractStreamDelta(string jsonChunk, out bool isReasoning)
    {
        isReasoning = false;
        try
        {
            using var doc = JsonDocument.Parse(jsonChunk);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                return string.Empty;
            }

            var choice = choices[0];
            if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
            {
                if (delta.TryGetProperty("reasoning_content", out var rProp) &&
                    rProp.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrEmpty(rProp.GetString()))
                {
                    isReasoning = true;
                }

                if (delta.TryGetProperty("content", out var cProp) && cProp.ValueKind == JsonValueKind.String)
                {
                    return cProp.GetString() ?? string.Empty;
                }
            }
        }
        catch
        {
            // Bỏ qua mảnh SSE hỏng lẻ tẻ
        }

        return string.Empty;
    }

    public static string StripThinkingBlocks(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var cleaned = ThinkBlockRegex().Replace(raw, string.Empty);
        return cleaned.Trim();
    }

    [GeneratedRegex(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThinkBlockRegex();

    /// <summary>
    /// Bộ lọc luồng ký tự trực tuyến để giấu khối <c>&lt;think&gt;...&lt;/think&gt;</c> của Qwen3/QwQ
    /// mà không chặn việc hiển thị từng chữ ở phần câu trả lời chính thức.
    /// </summary>
    private sealed class StreamingThinkFilter
    {
        private const string OpenTag = "<think>";
        private const string CloseTag = "</think>";

        private readonly StringBuilder _buffer = new();
        private bool _decidedInitial;
        private bool _inThink;
        private bool _trimmedLeadingAfterThink;

        public string Push(string chunk, out bool insideThink)
        {
            _buffer.Append(chunk);
            var text = _buffer.ToString();

            if (!_decidedInitial)
            {
                var trimmedStart = text.TrimStart();
                if (trimmedStart.Length == 0)
                {
                    insideThink = false;
                    return string.Empty;
                }

                if (OpenTag.StartsWith(trimmedStart, StringComparison.OrdinalIgnoreCase) &&
                    trimmedStart.Length < OpenTag.Length)
                {
                    // Chờ thêm vài ký tự để biết chắc có mở thẻ <think> không
                    insideThink = false;
                    return string.Empty;
                }

                _decidedInitial = true;
                if (trimmedStart.StartsWith(OpenTag, StringComparison.OrdinalIgnoreCase))
                {
                    _inThink = true;
                    var afterOpen = trimmedStart[OpenTag.Length..];
                    _buffer.Clear().Append(afterOpen);
                    text = afterOpen;
                }
                else
                {
                    _trimmedLeadingAfterThink = true;
                }
            }

            if (_inThink)
            {
                var closeIdx = text.IndexOf(CloseTag, StringComparison.OrdinalIgnoreCase);
                if (closeIdx < 0)
                {
                    // Chỉ giữ lại vài ký tự đuôi phòng thẻ </think> bị cắt đôi giữa 2 mảnh SSE
                    if (text.Length > CloseTag.Length)
                    {
                        _buffer.Remove(0, text.Length - CloseTag.Length);
                    }

                    insideThink = true;
                    return string.Empty;
                }

                _inThink = false;
                text = text[(closeIdx + CloseTag.Length)..];
            }

            if (!_trimmedLeadingAfterThink)
            {
                text = text.TrimStart('\r', '\n', ' ');
                if (text.Length == 0)
                {
                    _buffer.Clear();
                    insideThink = false;
                    return string.Empty;
                }

                _trimmedLeadingAfterThink = true;
            }

            _buffer.Clear();
            insideThink = false;
            return text;
        }

        public string Flush()
        {
            if (_inThink || _buffer.Length == 0)
            {
                _buffer.Clear();
                return string.Empty;
            }

            var rest = _buffer.ToString();
            _buffer.Clear();
            return rest;
        }
    }
}
