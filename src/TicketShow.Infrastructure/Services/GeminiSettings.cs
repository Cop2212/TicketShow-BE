namespace TicketShow.Infrastructure.Services;

public sealed class GeminiSettings
{
    public const string SectionName = "Gemini";

    public bool Enabled { get; set; } = true;
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "gemini-4-hydrogen";

    /// <summary>
    /// Endpoint mặc định ổn định là v1/ (có thể đổi sang https://generativelanguage.googleapis.com/v1beta/ trong appsettings nếu tài khoản cần).
    /// </summary>
    public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1/";

    /// <summary>
    /// Header Api-Revision cho REST Interactions API (May 2026 steps + response_format schema).
    /// </summary>
    public string ApiRevision { get; set; } = "2026-05-20";

    /// <summary>
    /// Mức suy luận mặc định "low" cho gemini-4-hydrogen để phản hồi nhanh & không cạn ngân sách token.
    /// Lưu ý: không dùng "minimal" trên Gemini 4 (chỉ hỗ trợ trên gemini-3.5-flash-lite).
    /// </summary>
    public string? ThinkingLevel { get; set; } = "low";

    public int TimeoutSeconds { get; set; } = 25;
    public int MaxOutputTokens { get; set; } = 4096;
}
