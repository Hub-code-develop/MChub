using Iridium.Models.Authentication;
using Iridium.Minecraft;
using Iridium.Authentication;
using MChub.Core.Helpers;
using MChub.Core.Minecraft.Classes;
using MChub.Core.Services;
using MChub.Localization;
using Tio.Avalonia.Standard.Modules.DiskIO;
using Tio.Avalonia.Standard.Modules.Extensions;

namespace MChub.Core.Minecraft.Services;

public static class AccountRefresher
{
    public static async Task<MinecraftAccount?> RefreshMicrosoft(MinecraftAccount account)
    {
        if (account.AccountType != AccountType.Microsoft || string.IsNullOrEmpty(account.RefreshToken))
            return null;

        try
        {
            // 构建期未配置微软客户端 ID —— 无法刷新,静默跳过(账号保持原样)。
            if (!CredentialsService.HasMicrosoftClientId)
            {
                Logger.Warning("跳过微软账号刷新：此构建未配置 MICROSOFT_CLIENT_ID。");
                return null;
            }

            Logger.Info(string.Format(LogLanguageManager.Instance.accountRefresher_microsoftRefreshStart.CurrentValue(), account.Name));

            var authenticator = new MicrosoftAuthenticator(CredentialsService.MicrosoftClientId!);
            var authResult = await authenticator.RefreshAsync(new MicrosoftAccount(account.Name, (Guid)account.Uuid!,
                account.AccessToken, account.RefreshToken, account.LastLoginTime));

            var newAccount = new MinecraftAccount(AccountType.Microsoft)
            {
                CreateAt = account.CreateAt,
                LastLoginTime = account.LastLoginTime,
                LastRefreshTime = DateTime.Now,
                RefreshToken = authResult.RefreshToken,
                AccessToken = authResult.AccessToken,
                Uuid = authResult.Uuid,
                Name = authResult.Name,
                Skin = account.Skin ?? MinecraftAccount.SteveSkin,
                AccountNote = account.AccountNote
            };

            Logger.Info(string.Format(LogLanguageManager.Instance.accountRefresher_microsoftRefreshComplete.CurrentValue(), newAccount.Name));
            return newAccount;
        }
        catch (Exception e)
        {
            Logger.Error(string.Format(LogLanguageManager.Instance.accountRefresher_microsoftRefreshFailed.CurrentValue(), account.Name, e));
            return null;
        }
    }

    /// <summary>
    /// 启动游戏前刷新单个外置登录账号的访问令牌。
    /// 外置登录(Yggdrasil)的 accessToken 有有效期,过期后 authlib-injector 代理到认证服务器
    /// 会返回 "Invalid access token",客户端 fetchProperties 失败,服务器就会判定为「非法客户端/非法会话」。
    /// 故启动前必须像微软账号一样先刷新,不能把配置里存的旧 token 原样传给游戏。
    /// 刷新失败(token 已被彻底作废)时返回 null,由调用方提示用户重新登录。
    /// </summary>
    public static async Task<MinecraftAccount?> RefreshYggdrasilAccessToken(MinecraftAccount account)
    {
        if (account.AccountType != AccountType.Yggdrasil ||
            string.IsNullOrWhiteSpace(account.YggdrasilServerUrl) ||
            string.IsNullOrWhiteSpace(account.AccessToken) ||
            string.IsNullOrWhiteSpace(account.ClientToken) ||
            !account.Uuid.HasValue)
            return null;

        try
        {
            var authenticator = new YggdrasilAuthenticator(account.YggdrasilServerUrl);
            var refreshed = await authenticator.RefreshAsync(new Iridium.Models.Authentication.YggdrasilAccount(
                account.Name, account.Uuid.Value, account.AccessToken,
                account.YggdrasilServerUrl, account.ClientToken));

            var updated = new MinecraftAccount(AccountType.Yggdrasil)
            {
                CreateAt = account.CreateAt,
                LastLoginTime = account.LastLoginTime,
                LastRefreshTime = DateTime.Now,
                AccessToken = refreshed.AccessToken,
                ClientToken = refreshed.ClientToken,
                Uuid = refreshed.Uuid,
                Name = refreshed.Name,
                YggdrasilServerUrl = account.YggdrasilServerUrl,
                Skin = account.Skin ?? MinecraftAccount.SteveSkin,
                AccountNote = account.AccountNote,
                ServerNote = account.ServerNote,
                MetaData = account.MetaData,
                Email = account.Email,
                Password = account.Password
            };

            Logger.Info(string.Format(LogLanguageManager.Instance.accountRefresher_yggdrasilLoginComplete.CurrentValue(),
                updated.Name, 1, 0, 0));
            return updated;
        }
        catch (Exception e)
        {
            Logger.Error(string.Format(LogLanguageManager.Instance.accountRefresher_yggdrasilLoginFailed.CurrentValue(),
                account.Name, e));

            // 令牌已被认证服务器彻底吊销时，若本地保存了站点凭据，则用账号密码完整重登一次，
            // 避免每次启动都要求用户手动重新登录（刷新出来的新令牌会由启动流程写回配置）。
            if (!string.IsNullOrWhiteSpace(account.Email) && !string.IsNullOrWhiteSpace(account.Password))
            {
                try
                {
                    var relogin = await RefreshYggdrasil(account, [account]);
                    var matched = relogin?.Refreshed.FirstOrDefault(candidate => candidate.Uuid == account.Uuid)
                                  ?? relogin?.Refreshed.FirstOrDefault();
                    if (matched is not null)
                    {
                        Logger.Info(string.Format(LogLanguageManager.Instance.accountRefresher_yggdrasilLoginComplete.CurrentValue(),
                            matched.Name, 1, 0, 0));
                        return matched;
                    }
                }
                catch (Exception reloginError)
                {
                    Logger.Error(string.Format(LogLanguageManager.Instance.accountRefresher_yggdrasilLoginFailed.CurrentValue(),
                        account.Name, reloginError));
                }
            }

            return null;
        }
    }

    public static async Task<YggdrasilRefreshResult?> RefreshYggdrasil(
        MinecraftAccount account,
        IEnumerable<MinecraftAccount> allAccounts)
    {
        if (account.AccountType != AccountType.Yggdrasil ||
            string.IsNullOrEmpty(account.YggdrasilServerUrl) ||
            string.IsNullOrEmpty(account.Email) ||
            string.IsNullOrEmpty(account.Password))
            return null;

        try
        {
            Logger.Info(string.Format(LogLanguageManager.Instance.accountRefresher_yggdrasilLoginStart.CurrentValue(), account.Name, account.YggdrasilServerUrl));

            var normalizedUrl = UrlHelper.NormalizeUrl(account.YggdrasilServerUrl);
            var existingAccounts = allAccounts
                .Where(candidate => candidate.AccountType == AccountType.Yggdrasil &&
                                    candidate.Email == account.Email &&
                                    candidate.Password == account.Password &&
                                    string.Equals(
                                        UrlHelper.NormalizeUrl(candidate.YggdrasilServerUrl ?? string.Empty),
                                        normalizedUrl,
                                        StringComparison.OrdinalIgnoreCase))
                .ToList();

            var authenticator = new YggdrasilAuthenticator(account.YggdrasilServerUrl);
            var authenticatedAccounts = await authenticator.AuthenticateAsync(account.Email, account.Password);

            var existingByUuid = existingAccounts
                .Where(candidate => candidate.Uuid.HasValue)
                .GroupBy(candidate => candidate.Uuid!.Value)
                .ToDictionary(group => group.Key, group => group.First());
            var refreshedAccounts = new List<MinecraftAccount>();
            var refreshedUuids = new HashSet<Guid>();

            foreach (var authenticatedAccount in authenticatedAccounts)
            {
                if (!refreshedUuids.Add(authenticatedAccount.Uuid)) continue;

                existingByUuid.TryGetValue(authenticatedAccount.Uuid, out var existingAccount);
                refreshedAccounts.Add(await CreateYggdrasilAccount(
                    authenticatedAccount,
                    account,
                    existingAccount));
            }

            var updated = refreshedAccounts.Where(candidate => existingByUuid.ContainsKey(candidate.Uuid!.Value))
                .ToList();
            var added = refreshedAccounts.Where(candidate => !existingByUuid.ContainsKey(candidate.Uuid!.Value))
                .ToList();
            var removed = existingAccounts.Where(candidate =>
                    !candidate.Uuid.HasValue || !refreshedUuids.Contains(candidate.Uuid.Value))
                .ToList();

            Logger.Info(string.Format(LogLanguageManager.Instance.accountRefresher_yggdrasilLoginComplete.CurrentValue(),
                account.Name, refreshedAccounts.Count, added.Count, removed.Count));
            return new YggdrasilRefreshResult(existingAccounts, refreshedAccounts, updated, added, removed);
        }
        catch (Exception e)
        {
            Logger.Error(string.Format(LogLanguageManager.Instance.accountRefresher_yggdrasilLoginFailed.CurrentValue(), account.Name, e));
            return null;
        }
    }

    private static async Task<MinecraftAccount> CreateYggdrasilAccount(
        YggdrasilAccount authenticatedAccount,
        MinecraftAccount loginAccount,
        MinecraftAccount? existingAccount)
    {
        var skinBase64 = MinecraftAccount.SteveSkin;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var skinStream = await SkinProvider.GetYggdrasilSkinDataAsync(authenticatedAccount, cts.Token);
            using var ms = new MemoryStream();
            await skinStream.CopyToAsync(ms, cts.Token);
            skinBase64 = ms.ToArray().ToBase64();
        }
        catch (Exception e)
        {
            Logger.Error(LogLanguageManager.Instance.accountRefresher_skinFetchFailed.CurrentValue(), e);
        }

        return new MinecraftAccount(AccountType.Yggdrasil)
        {
            AccessToken = authenticatedAccount.AccessToken,
            ClientToken = authenticatedAccount.ClientToken,
            CreateAt = existingAccount?.CreateAt ?? DateTime.Now,
            LastLoginTime = existingAccount?.LastLoginTime ?? DateTime.MinValue,
            LastRefreshTime = DateTime.Now,
            Uuid = authenticatedAccount.Uuid,
            Name = authenticatedAccount.Name,
            YggdrasilServerUrl = loginAccount.YggdrasilServerUrl,
            Skin = skinBase64,
            AccountNote = existingAccount?.AccountNote,
            ServerNote = existingAccount?.ServerNote ?? loginAccount.ServerNote,
            MetaData = authenticatedAccount.MetaData,
            Email = loginAccount.Email,
            Password = loginAccount.Password
        };
    }
}

public record YggdrasilRefreshResult(
    IReadOnlyList<MinecraftAccount> Existing,
    IReadOnlyList<MinecraftAccount> Refreshed,
    IReadOnlyList<MinecraftAccount> Updated,
    IReadOnlyList<MinecraftAccount> Added,
    IReadOnlyList<MinecraftAccount> Removed);
