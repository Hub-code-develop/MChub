using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MChub.Bedrock.Standard.Interface;

namespace MChub.Bedrock.MacOS;

/// <summary>
/// 把当前 Xbox 账号转换成 MChub.XUserHook 需要的会话文件。
/// macOS 上启动器是原生进程，无法充当 Win32 命名管道服务端，因此改为把会话 JSON
/// 写进 Wine 前缀目录，并通过 MCHUB_XUSER_SESSION 环境变量交给游戏进程内的 Hook 读取。
/// 认证流程与 Linux 的 XboxPreauthService 保持一致（设备令牌 + 用户令牌 + XSTS + SISU）。
/// </summary>
internal sealed class MacXUserSession
{
    // BCRYPT_ECDSA_PRIVATE_P256_MAGIC(0x32534345) + cbKey(32) + X(32) + Y(32) + d(32)
    private const int EcPrivateBlobLength = 104;

    private const string XboxAppId = "0000000048183522";
    private const string DeviceAuthEndpoint = "https://device.auth.xboxlive.com/device/authenticate";
    private const string UserAuthEndpoint = "https://user.auth.xboxlive.com/user/authenticate";
    private const string XstsEndpoint = "https://xsts.auth.xboxlive.com/xsts/authorize";
    private const string SisuEndpoint = "https://sisu.xboxlive.com/authorize";
    private const string ProfileRelyingParty = "http://xboxlive.com";
    private const string PlayFabRelyingParty = "https://b980a380.minecraft.playfabapi.com/";
    private const string MultiplayerRelyingParty = "https://multiplayer.minecraft.net/";
    private const string RealmsRelyingParty = "https://pocket.realms.minecraft.net/";
    private const string LicensingRelyingParty = "http://licensing.xboxlive.com";

    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };

    public async Task<string> PrepareAsync(MacBedrockRuntime runtime, BedrockAuthentication account,
        CancellationToken cancellationToken)
    {
        var directory = Path.Combine(runtime.PrefixPath, "portal-xbox");
        Directory.CreateDirectory(directory);

        using var key = LoadOrCreateKey(Path.Combine(directory, "xuser-key.pem"));
        var deviceId = LoadOrCreateDeviceId(Path.Combine(directory, "device-id.txt"));
        var publicKey = key.ExportParameters(false);
        var proofKey = new
        {
            alg = "ES256",
            crv = "P-256",
            kty = "EC",
            use = "sig",
            x = Convert.ToBase64String(publicKey.Q.X!),
            y = Convert.ToBase64String(publicKey.Q.Y!)
        };

        var device = await PostAsync(DeviceAuthEndpoint, new
        {
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT",
            Properties = new
            {
                AuthMethod = "ProofOfPossession",
                Id = deviceId,
                DeviceType = "Win32",
                Version = "10.0.22631",
                ProofKey = proofKey
            }
        }, key, cancellationToken).ConfigureAwait(false);
        var deviceToken = RequiredString(device, "Token");

        var user = await PostAsync(UserAuthEndpoint, new
        {
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT",
            Properties = new
            {
                AuthMethod = "RPS",
                SiteName = "user.auth.xboxlive.com",
                RpsTicket = "t=" + account.AccessToken
            }
        }, key, cancellationToken).ConfigureAwait(false);
        var userToken = RequiredString(user, "Token");

        // Hook 的 xbl_* 需要 http://xboxlive.com 这一段：优先用 SISU 的 profile 令牌。
        var profile = await AuthorizeSisuAsync(ProfileRelyingParty, account.AccessToken, deviceToken, userToken,
            proofKey, key, cancellationToken).ConfigureAwait(false);
        var playFab = await AuthorizeSisuAsync(PlayFabRelyingParty, account.AccessToken, deviceToken, userToken,
            proofKey, key, cancellationToken).ConfigureAwait(false);
        var multiplayer = await AuthorizeSisuAsync(MultiplayerRelyingParty, account.AccessToken, deviceToken,
            userToken, proofKey, key, cancellationToken).ConfigureAwait(false);
        var realms = await AuthorizeSisuAsync(RealmsRelyingParty, account.AccessToken, deviceToken, userToken,
            proofKey, key, cancellationToken).ConfigureAwait(false);
        var licensing = await AuthorizeSisuAsync(LicensingRelyingParty, account.AccessToken, deviceToken, userToken,
            proofKey, key, cancellationToken).ConfigureAwait(false);

        var profileClaims = Claims(profile);
        var document = new Dictionary<string, string>
        {
            ["ecc_private_blob_b64"] = Convert.ToBase64String(ExportBcryptBlob(key)),
            ["xbl_xuid"] = OptionalString(profileClaims, "xid") ?? account.Xuid,
            ["xbl_gamertag"] = OptionalString(profileClaims, "gtg") ?? account.Gamertag,
            ["xbl_uhs"] = UserHash(profile),
            ["xbl_token"] = RequiredString(profile, "Token"),
            ["xbl_token_expiry_epoch"] = ExpiryEpoch(profile),
            ["sisu_rp"] = PlayFabRelyingParty,
            ["sisu_uhs"] = UserHash(playFab),
            ["sisu_token"] = RequiredString(playFab, "Token"),
            ["sisu_expiry_epoch"] = ExpiryEpoch(playFab),
            ["mp_rp"] = MultiplayerRelyingParty,
            ["mp_uhs"] = UserHash(multiplayer),
            ["mp_token"] = RequiredString(multiplayer, "Token"),
            ["mp_expiry_epoch"] = ExpiryEpoch(multiplayer),
            ["realms_rp"] = RealmsRelyingParty,
            ["realms_uhs"] = UserHash(realms),
            ["realms_token"] = RequiredString(realms, "Token"),
            ["realms_expiry_epoch"] = ExpiryEpoch(realms),
            ["lic_rp"] = LicensingRelyingParty,
            ["lic_uhs"] = UserHash(licensing),
            ["lic_token"] = RequiredString(licensing, "Token"),
            ["lic_expiry_epoch"] = ExpiryEpoch(licensing)
        };
        AddOptional(document, "xbl_age_group", OptionalString(profileClaims, "agg"));
        AddOptional(document, "xbl_privileges", OptionalString(profileClaims, "prv"));
        AddOptional(document, "xbl_modern_gamertag", OptionalString(profileClaims, "mgt"));
        AddOptional(document, "xbl_modern_gamertag_suffix", OptionalString(profileClaims, "mgs"));
        AddOptional(document, "xbl_unique_modern_gamertag", OptionalString(profileClaims, "umg"));

        var path = Path.Combine(directory, "xuser-session.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(document), cancellationToken)
            .ConfigureAwait(false);
        TryRestrictPermissions(path);
        return path;
    }

    /// <summary>SISU 失败时退回设备绑定的 XSTS，保证会话字段始终可用。</summary>
    private static async Task<JsonElement> AuthorizeSisuAsync(string relyingParty, string accessToken,
        string deviceToken, string userToken, object proofKey, ECDsa key, CancellationToken cancellationToken)
    {
        var body = new Dictionary<string, object?>
        {
            // deviceToken 必须是小写开头，Xbox Live 对字段名大小写敏感。
            ["AccessToken"] = "t=" + accessToken,
            ["AppId"] = XboxAppId,
            ["deviceToken"] = deviceToken,
            ["Sandbox"] = "RETAIL",
            ["UseModernGamertag"] = true,
            ["SiteName"] = "user.auth.xboxlive.com",
            ["RelyingParty"] = relyingParty,
            ["OfferTermsAcceptance"] = true,
            ["AcceptOffers"] = true,
            ["ProofKey"] = proofKey
        };
        try
        {
            var response = await PostAsync(SisuEndpoint, body, key, cancellationToken).ConfigureAwait(false);
            if (response.TryGetProperty("AuthorizationToken", out var authorization) &&
                authorization.ValueKind == JsonValueKind.Object &&
                authorization.TryGetProperty("Token", out var token) && token.ValueKind == JsonValueKind.String)
                return authorization.Clone();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException)
        {
        }
        catch (InvalidOperationException)
        {
        }

        // 与 Linux 侧一致：先用设备绑定 XSTS，再退回普通 XSTS。
        foreach (var deviceBound in new[] { true, false })
        {
            try
            {
                var properties = new Dictionary<string, object?>
                {
                    ["SandboxId"] = "RETAIL",
                    ["UserTokens"] = new[] { userToken }
                };
                if (deviceBound)
                {
                    properties["DeviceToken"] = deviceToken;
                    properties["ProofKey"] = proofKey;
                }

                var xsts = await PostAsync(XstsEndpoint, new
                {
                    RelyingParty = relyingParty,
                    TokenType = "JWT",
                    Properties = properties
                }, key, cancellationToken).ConfigureAwait(false);
                if (xsts.TryGetProperty("Token", out var token) && token.ValueKind == JsonValueKind.String)
                    return xsts.Clone();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (HttpRequestException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        throw new InvalidOperationException("both SISU and XSTS authorization failed for " + relyingParty);
    }

    private static async Task<JsonElement> PostAsync(string url, object body, ECDsa key,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(body);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(payload)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("User-Agent", "XAL Xbox Live Game (Windows; SDK; 1.0.0.0)");
        request.Headers.TryAddWithoutValidation("x-xbl-contract-version", "1");
        request.Headers.TryAddWithoutValidation("Signature", Sign(key, new Uri(url).AbsolutePath, payload));
        using var response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Xbox auth request failed with status " + (int)response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Xbox 签名头：版本(4, BE) + 时间戳(8, BE, 100ns) + 64 字节 ECDSA P-256 签名。
    /// 被签名的策略串由版本、方法、路径、Authorization 与 body 以 0 分隔组成。
    /// </summary>
    private static string Sign(ECDsa key, string path, byte[] body)
    {
        var version = BigEndian(BitConverter.GetBytes(1));
        var timestamp = BigEndian(BitConverter.GetBytes(
            (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 11644473600L) * 10000000L));
        using var stream = new MemoryStream();
        stream.Write(version);
        stream.WriteByte(0);
        stream.Write(timestamp);
        stream.WriteByte(0);
        stream.Write(Encoding.UTF8.GetBytes("POST"));
        stream.WriteByte(0);
        stream.Write(Encoding.UTF8.GetBytes(path));
        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.Write(body);
        stream.WriteByte(0);
        var signature = key.SignData(stream.ToArray(), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var result = new byte[76];
        version.CopyTo(result, 0);
        timestamp.CopyTo(result, 4);
        signature.CopyTo(result, 12);
        return Convert.ToBase64String(result);
    }

    private static byte[] BigEndian(byte[] value)
    {
        if (BitConverter.IsLittleEndian) Array.Reverse(value);
        return value;
    }

    private static JsonElement Claims(JsonElement token)
    {
        if (token.TryGetProperty("DisplayClaims", out var display) && display.ValueKind == JsonValueKind.Object &&
            display.TryGetProperty("xui", out var xui) && xui.ValueKind == JsonValueKind.Array &&
            xui.GetArrayLength() > 0)
            return xui[0];
        return default;
    }

    private static string UserHash(JsonElement token)
    {
        var claims = Claims(token);
        if (claims.ValueKind == JsonValueKind.Object && OptionalString(claims, "uhs") is { Length: > 0 } uhs)
            return uhs;
        throw new InvalidDataException("Xbox token has no user hash");
    }

    private static string RequiredString(JsonElement element, string name) =>
        OptionalString(element, name) is { Length: > 0 } value
            ? value
            : throw new InvalidDataException("missing Xbox token field: " + name);

    private static string? OptionalString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Hook 侧用 epoch 秒做过期判断，Xbox 返回的是 ISO8601 的 NotAfter。</summary>
    private static string ExpiryEpoch(JsonElement token)
    {
        if (OptionalString(token, "NotAfter") is { Length: > 0 } notAfter &&
            DateTimeOffset.TryParse(notAfter, out var parsed))
            return parsed.ToUnixTimeSeconds().ToString();
        return DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString();
    }

    private static void AddOptional(IDictionary<string, string> document, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value)) document[key] = value;
    }

    private static ECDsa LoadOrCreateKey(string path)
    {
        if (File.Exists(path))
        {
            var loaded = ECDsa.Create();
            loaded.ImportFromPem(File.ReadAllText(path));
            return loaded;
        }

        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllText(path, key.ExportPkcs8PrivateKeyPem());
        TryRestrictPermissions(path);
        return key;
    }

    private static string LoadOrCreateDeviceId(string path)
    {
        if (File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } existing)
            return existing;
        var value = "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}";
        File.WriteAllText(path, value);
        TryRestrictPermissions(path);
        return value;
    }

    private static byte[] ExportBcryptBlob(ECDsa key)
    {
        var parameters = key.ExportParameters(true);
        var blob = new byte[EcPrivateBlobLength];
        BitConverter.GetBytes(0x32534345).CopyTo(blob, 0);
        BitConverter.GetBytes(32).CopyTo(blob, 4);
        parameters.Q.X!.CopyTo(blob, 8);
        parameters.Q.Y!.CopyTo(blob, 40);
        parameters.D!.CopyTo(blob, 72);
        return blob;
    }

    private static void TryRestrictPermissions(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception)
        {
        }
    }
}
