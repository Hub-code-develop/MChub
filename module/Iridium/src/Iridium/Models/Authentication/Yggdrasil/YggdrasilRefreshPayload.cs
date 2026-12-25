using System.Text.Json.Serialization;

namespace Iridium.Models.Authentication.Yggdrasil;

public record Agent {
    [JsonPropertyName("version")] public int Version { get; init; }
    [JsonPropertyName("name")] public required string Name { get; init; }
}

public record SelectedProfile {
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("name")] public required string Name { get; init; }
}

public record YggdrasilAuthenticatePayload {
    [JsonPropertyName("requestUser")] public bool RequestUser { get; init; }
    [JsonPropertyName("username")] public required string Username { get; init; }
    [JsonPropertyName("password")] public required string Password { get; init; }
    [JsonPropertyName("clientToken")] public required string ClientToken { get; init; }

    [JsonPropertyName("agent")]
    public Agent Agent { get; set; } = new() {
        Name = "Minecraft",
        Version = 1
    };
}

public class YggdrasilRefreshPayload {
    [JsonPropertyName("accessToken")] public required string AccessToken { get; init; }
    [JsonPropertyName("clientToken")] public required string ClientToken { get; init; }
    [JsonPropertyName("requestUser")] public required bool RequestUser { get; init; }

    /// <summary>
    /// 可选。仅当令牌尚未绑定角色时才应发送；已绑定角色的令牌带上 selectedProfile
    /// 会被部分认证服务器（如 Blessing Skin / Yggdrasil API 5.2.1）以 400
    /// "The player requested doesn't match with that token." 拒绝。
    /// </summary>
    [JsonPropertyName("selectedProfile")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SelectedProfile? SelectedProfile { get; init; }
}

[JsonSerializable(typeof(YggdrasilRefreshPayload))]
[JsonSerializable(typeof(YggdrasilAuthenticatePayload))]
public sealed partial class YggdrasilRequestPayloadContext : JsonSerializerContext;