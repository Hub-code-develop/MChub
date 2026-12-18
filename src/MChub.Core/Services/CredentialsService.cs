using System.Reflection;

namespace MChub.Core.Services;

public static class CredentialsService
{
    private const string CurseForgeApiKeyEnvironmentVariable = "CURSEFORGE_API_KEY";
    private const string CurseForgeApiKeyMetadataKey = "MChub.CurseForgeApiKey";

    private const string MicrosoftClientIdMetadataKey = "MChub.MicrosoftClientId";
    private const string MicrosoftClientIdEnvironmentVariable = "MICROSOFT_CLIENT_ID";

    public const string GravityConeUptimeApiKeyEnvironmentVariable = "GRAVITYCONE_UPTIME_API_KEY";
    private const string GravityConeUptimeApiKeyMetadataKey = "MChub.GravityConeUptimeApiKey";

    public const string TelemetryApiKeyEnvironmentVariable = "PORTAL_TELEMETRY_API_KEY";
    private const string TelemetryApiKeyMetadataKey = "MChub.TelemetryApiKey";
    public const string TelemetryUrlEnvironmentVariable = "PORTAL_TELEMETRY_URL";
    private const string TelemetryUrlMetadataKey = "MChub.TelemetryUrl";

    private const string LittleSkinClientIdEnvironmentVariable = "LITTLESKIN_CLIENT_ID";
    private const string LittleSkinClientIdMetadataKey = "MChub.LittleSkinClientId";

    public static string? CurseForgeApiKey =>
        GetValue(CurseForgeApiKeyMetadataKey, CurseForgeApiKeyEnvironmentVariable);

    public static string? GravityConeUptimeApiKey =>
        GetValue(GravityConeUptimeApiKeyMetadataKey, GravityConeUptimeApiKeyEnvironmentVariable);

    // 构建期未注入 MICROSOFT_CLIENT_ID 时为 null,微软登录在此构建中不可用。
    // 声明为 string? 以强制所有调用点判空,避免把 null 传进 MicrosoftAuthenticator
    // 后在 OAuth 深处抛 ArgumentNullException,再被 UI 误报成「网络错误」。
    public static string? MicrosoftClientId =>
        GetValue(MicrosoftClientIdMetadataKey, MicrosoftClientIdEnvironmentVariable);

    public static bool HasMicrosoftClientId => !string.IsNullOrWhiteSpace(MicrosoftClientId);

    public static string? TelemetryApiKey => GetValue(TelemetryApiKeyMetadataKey, TelemetryApiKeyEnvironmentVariable);

    public static string? TelemetryUrl => GetValue(TelemetryUrlMetadataKey, TelemetryUrlEnvironmentVariable);

    public static string? LittleSkinClientId =>
        GetValue(LittleSkinClientIdMetadataKey, LittleSkinClientIdEnvironmentVariable);

    private static string? GetValue(string metadataKey, string environmentVariable)
    {
        var embedded = typeof(CredentialsService).Assembly
            .GetCustomAttributes(false)
            .OfType<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == metadataKey)?.Value;
        if (!string.IsNullOrWhiteSpace(embedded))
            return embedded;

        var value = Environment.GetEnvironmentVariable(environmentVariable)?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
