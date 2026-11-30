using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace RestaurantFoodManagerSystem.Infrastructure.Ai;

/// <summary>
/// Quản lý cấu hình Qwen/ngrok đang chạy thực tế: ưu tiên cấu hình Admin cập nhật nóng
/// (lưu ngoài Git để không mất khi restart nhưng không lộ key), rơi về <c>.env</c> / <c>appsettings.json</c>.
/// </summary>
public sealed class AiRuntimeConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _sync = new();
    private readonly ILogger<AiRuntimeConfigStore> _logger;
    private readonly string? _persistFilePath;
    private readonly int _timeoutSeconds;
    private readonly int _maxConcurrency;
    private readonly string _envBaseUrl;
    private readonly string _envModel;
    private readonly string _envApiKey;

    private PersistedAiConfig? _runtimeOverride;

    public AiRuntimeConfigStore(IConfiguration configuration, ILogger<AiRuntimeConfigStore> logger)
    {
        _logger = logger;

        var options = configuration.GetSection(AiOptions.SectionName).Get<AiOptions>() ?? new AiOptions();

        var rawBaseUrl = FirstNonEmpty(
            options.BaseUrl,
            Environment.GetEnvironmentVariable("QWEN_BASE_URL"));
        var rawModel = FirstNonEmpty(
            options.Model,
            Environment.GetEnvironmentVariable("QWEN_MODEL"),
            AiOptions.DefaultModel);
        var rawApiKey = FirstNonEmpty(
            options.ApiKey,
            Environment.GetEnvironmentVariable("QWEN_API_KEY"));

        _envBaseUrl = NormalizeBaseUrlOrEmpty(rawBaseUrl);
        _envModel = string.IsNullOrWhiteSpace(rawModel) ? AiOptions.DefaultModel : rawModel.Trim();
        _envApiKey = rawApiKey.Trim();
        _timeoutSeconds = Math.Clamp(options.TimeoutSeconds <= 0 ? 90 : options.TimeoutSeconds, 5, 90);
        _maxConcurrency = Math.Clamp(options.MaxConcurrency <= 0 ? 2 : options.MaxConcurrency, 1, 10);
        _persistFilePath = ResolvePersistPath(options.RuntimeConfigPath);

        LoadFromDiskSafe();
    }

    public AiRuntimeSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            if (_runtimeOverride is not null)
            {
                var model = string.IsNullOrWhiteSpace(_runtimeOverride.Model)
                    ? _envModel
                    : _runtimeOverride.Model.Trim();
                return new AiRuntimeSnapshot(
                    _runtimeOverride.BaseUrl ?? string.Empty,
                    model,
                    _runtimeOverride.ApiKey ?? string.Empty,
                    _timeoutSeconds,
                    _maxConcurrency,
                    "runtime",
                    _runtimeOverride.UpdatedAtUtc);
            }

            return new AiRuntimeSnapshot(
                _envBaseUrl,
                _envModel,
                _envApiKey,
                _timeoutSeconds,
                _maxConcurrency,
                string.IsNullOrWhiteSpace(_envBaseUrl) ? "unconfigured" : "config",
                null);
        }
    }

    public AiRuntimeSnapshot Update(string? baseUrl, string? model, string? apiKey, bool clearApiKey = false)
    {
        var normalizedUrl = ValidateAndNormalizeBaseUrl(baseUrl);
        var normalizedModel = string.IsNullOrWhiteSpace(model)
            ? GetSnapshot().Model
            : model.Trim();

        if (normalizedModel.Length > 160)
        {
            throw new ArgumentException("Tên model AI không được vượt quá 160 ký tự.");
        }

        PersistedAiConfig updated;
        lock (_sync)
        {
            var currentKey = _runtimeOverride?.ApiKey ?? _envApiKey;
            var nextKey = clearApiKey
                ? string.Empty
                : apiKey is null
                    ? currentKey
                    : apiKey.Trim();

            updated = new PersistedAiConfig
            {
                BaseUrl = normalizedUrl,
                Model = normalizedModel,
                ApiKey = nextKey,
                UpdatedAtUtc = DateTime.UtcNow
            };
            _runtimeOverride = updated;
            SaveToDiskSafe(updated);
        }

        return GetSnapshot();
    }

    public static string ValidateAndNormalizeBaseUrl(string? rawUrl)
    {
        var trimmed = (rawUrl ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return string.Empty;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("URL kết nối AI phải bắt đầu bằng http:// hoặc https:// (ví dụ link ngrok).");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException("URL kết nối AI không được chứa thông tin đăng nhập, query string hoặc fragment.");
        }

        if (IPAddress.TryParse(uri.Host, out var ip))
        {
            var bytes = ip.GetAddressBytes();
            if (bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254)
            {
                throw new ArgumentException("URL kết nối AI không hợp lệ (chặn dải link-local).");
            }
        }

        var cleaned = trimmed.TrimEnd('/');
        string[] knownSuffixes =
        [
            "/v1/chat/completions",
            "/v1/models",
            "/v1"
        ];

        foreach (var suffix in knownSuffixes)
        {
            if (cleaned.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned[..^suffix.Length].TrimEnd('/');
                break;
            }
        }

        return cleaned;
    }

    private static string NormalizeBaseUrlOrEmpty(string? rawUrl)
    {
        try
        {
            return ValidateAndNormalizeBaseUrl(rawUrl);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string FirstNonEmpty(params string?[] candidates)
    {
        foreach (var item in candidates)
        {
            if (!string.IsNullOrWhiteSpace(item))
            {
                return item;
            }
        }

        return string.Empty;
    }

    private static string? ResolvePersistPath(string? configuredPath)
    {
        var trimmed = (configuredPath ?? string.Empty).Trim();
        if (string.Equals(trimmed, "memory", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!string.IsNullOrEmpty(trimmed))
        {
            return Path.GetFullPath(trimmed);
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var baseDir = string.IsNullOrWhiteSpace(localAppData)
            ? AppContext.BaseDirectory
            : Path.Combine(localAppData, "RestaurantFoodManagerSystem");
        return Path.Combine(baseDir, "ai-runtime-config.json");
    }

    private void LoadFromDiskSafe()
    {
        if (string.IsNullOrEmpty(_persistFilePath) || !File.Exists(_persistFilePath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(_persistFilePath);
            var parsed = JsonSerializer.Deserialize<PersistedAiConfig>(json, JsonOptions);
            if (parsed is null)
            {
                return;
            }

            parsed.BaseUrl = NormalizeBaseUrlOrEmpty(parsed.BaseUrl);
            _runtimeOverride = parsed;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không đọc được file cấu hình runtime AI tại {Path}", _persistFilePath);
        }
    }

    private void SaveToDiskSafe(PersistedAiConfig config)
    {
        if (string.IsNullOrEmpty(_persistFilePath))
        {
            return;
        }

        try
        {
            var dir = Path.GetDirectoryName(_persistFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(_persistFilePath, json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không ghi được file cấu hình runtime AI tại {Path}", _persistFilePath);
        }
    }

    private sealed class PersistedAiConfig
    {
        public string? BaseUrl { get; set; }
        public string? Model { get; set; }
        public string? ApiKey { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
    }
}
