namespace RestaurantFoodManagerSystem.Infrastructure.Ai;

/// <summary>
/// Cấu hình kết nối Qwen chạy trên Kaggle qua tunnel ngrok (chuẩn OpenAI-compatible).
/// Có thể đặt qua <c>appsettings.json</c> (<c>Ai:*</c>) hoặc biến môi trường <c>.env</c>
/// (<c>Ai__BaseUrl</c> / <c>QWEN_BASE_URL</c>).
/// </summary>
public sealed class AiOptions
{
    public const string SectionName = "Ai";
    public const string DefaultModel = "Qwen/Qwen2.5-7B-Instruct";

    public string BaseUrl { get; set; } = string.Empty;
    public string Model { get; set; } = DefaultModel;
    public string ApiKey { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 90;
    public int MaxConcurrency { get; set; } = 2;

    /// <summary>
    /// Đường dẫn file JSON lưu cấu hình runtime khi Admin đổi link ngrok trên giao diện.
    /// Để trống = lưu tại <c>%LOCALAPPDATA%\RestaurantFoodManagerSystem\ai-runtime-config.json</c>;
    /// đặt <c>"memory"</c> trong test để chỉ giữ trong bộ nhớ.
    /// </summary>
    public string RuntimeConfigPath { get; set; } = string.Empty;
}

public sealed record AiRuntimeSnapshot(
    string BaseUrl,
    string Model,
    string ApiKey,
    int TimeoutSeconds,
    int MaxConcurrency,
    string Source,
    DateTime? UpdatedAtUtc)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl);

    public string GetMaskedApiKey()
    {
        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            return string.Empty;
        }

        var trimmed = ApiKey.Trim();
        return trimmed.Length <= 4
            ? "****"
            : $"****{trimmed[^4..]}";
    }
}
