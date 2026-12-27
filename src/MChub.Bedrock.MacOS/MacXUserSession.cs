using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using MChub.Bedrock.Standard.Interface;

namespace MChub.Bedrock.MacOS;

/// <summary>
/// 把当前 Xbox 账号转换成 MChub.XUserHook 需要的会话文件。
/// macOS 上启动器是原生进程，无法充当 Win32 命名管道服务端，因此改为把会话 JSON
/// 写进 Wine 前缀目录，并通过 MCHUB_XUSER_SESSION 环境变量交给游戏进程内的 Hook 读取。
/// </summary>
internal sealed class MacXUserSession
{
    // BCRYPT_ECDSA_PRIVATE_P256_MAGIC(0x32534345) + cbKey(32) + X(32) + Y(32) + d(32)
    private const int EcPrivateBlobLength = 104;

    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };

    public async Task<string> PrepareAsync(MacBedrockRuntime runtime, BedrockAuthentication account,
        CancellationToken cancellationToken)
    {
        var directory = Path.Combine(runtime.PrefixPath, "portal-xbox");
        Directory.CreateDirectory(directory);

        var privateBlob = LoadOrCreatePrivateBlob(Path.Combine(directory, "xuser-key.pem"));
        var identity = await GetXboxIdentityAsync(account.AccessToken, cancellationToken).ConfigureAwait(false);

        var document = new Dictionary<string, string>
        {
            ["ecc_private_blob_b64"] = Convert.ToBase64String(privateBlob),
            ["xbl_xuid"] = string.IsNullOrWhiteSpace(account.Xuid) ? identity.Xuid : account.Xuid,
            ["xbl_gamertag"] = account.Gamertag,
            ["xbl_token"] = identity.Token,
            ["xbl_uhs"] = identity.UserHash,
            ["xbl_token_expiry_epoch"] = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString(),
            ["sisu_token"] = string.Empty,
            ["sisu_uhs"] = string.Empty,
            ["sisu_expiry_epoch"] = string.Empty,
            ["mp_token"] = string.Empty,
            ["mp_uhs"] = string.Empty,
            ["mp_expiry_epoch"] = string.Empty,
            ["realms_token"] = string.Empty,
            ["realms_uhs"] = string.Empty,
            ["realms_expiry_epoch"] = string.Empty
        };

        var path = Path.Combine(directory, "xuser-session.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(document), cancellationToken)
            .ConfigureAwait(false);
        TryRestrictPermissions(path);
        return path;
    }

    private static async Task<(string Token, string UserHash, string Xuid)> GetXboxIdentityAsync(
        string msaAccessToken, CancellationToken cancellationToken)
    {
        using var userResponse = await Client.PostAsJsonAsync("https://user.auth.xboxlive.com/user/authenticate",
            new
            {
                Properties = new { AuthMethod = "RPS", SiteName = "user.auth.xboxlive.com", RpsTicket = "t=" + msaAccessToken },
                RelyingParty = "http://auth.xboxlive.com",
                TokenType = "JWT"
            }, cancellationToken).ConfigureAwait(false);
        userResponse.EnsureSuccessStatusCode();
        using var userDocument = JsonDocument.Parse(
            await userResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var userToken = Require(userDocument.RootElement, "Token");

        using var xstsResponse = await Client.PostAsJsonAsync("https://xsts.auth.xboxlive.com/xsts/authorize",
            new
            {
                Properties = new { SandboxId = "RETAIL", UserTokens = new[] { userToken } },
                RelyingParty = "http://xboxlive.com",
                TokenType = "JWT"
            }, cancellationToken).ConfigureAwait(false);
        xstsResponse.EnsureSuccessStatusCode();
        using var xstsDocument = JsonDocument.Parse(
            await xstsResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var claims = xstsDocument.RootElement.GetProperty("DisplayClaims").GetProperty("xui")[0];
        return (Require(xstsDocument.RootElement, "Token"), Require(claims, "uhs"), Require(claims, "xid"));
    }

    private static string Require(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("missing Xbox token field: " + name);
        return value.GetString()!;
    }

    private static byte[] LoadOrCreatePrivateBlob(string pemPath)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var loaded = false;
        if (File.Exists(pemPath))
        {
            try
            {
                ecdsa.ImportFromPem(File.ReadAllText(pemPath));
                loaded = true;
            }
            catch (CryptographicException)
            {
            }
        }

        if (!loaded)
        {
            try
            {
                File.WriteAllText(pemPath, ecdsa.ExportPkcs8PrivateKeyPem());
                TryRestrictPermissions(pemPath);
            }
            catch (IOException)
            {
            }
        }

        var parameters = ecdsa.ExportParameters(true);
        var blob = new byte[EcPrivateBlobLength];
        BitConverter.GetBytes(0x32534345u).CopyTo(blob, 0);
        BitConverter.GetBytes(32u).CopyTo(blob, 4);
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
        catch (IOException)
        {
        }
    }
}
