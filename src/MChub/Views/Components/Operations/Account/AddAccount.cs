using FluentAvalonia.UI.Controls;
using System.Collections.ObjectModel;
using MChub.Core.Minecraft.Classes;
using MChub.Core.Module.LittleSkin;
using TioUi.Common;
using TioUi.Controls;
using Minecraft = MChub.Core.Minecraft;

namespace MChub.Views.Components.Operations.Account;

public class AddAccount
{
    public static async Task<BedrockAccount?> Bedrock(string? hostId)
    {
        var options = new FAOverlayDialogOptions
        {
            Mode = FADialogMode.None,
            Buttons = FADialogButton.None,
            CanLightDismiss = false,
            CanDragMove = true,
            IsCloseButtonVisible = false,
            CanResize = false,
            VerticalAnchor = FAVerticalPosition.Top,
            VerticalOffset = 110
        };
        return await FAOverlayDialog.ShowCustomAsync<BedrockMicrosoft, BedrockMicrosoftViewModel, BedrockAccount>(
            new BedrockMicrosoftViewModel(), hostId, options);
    }

    public static async Task<AccountAdditionResult?> Main(string hostId,
        ObservableCollection<Minecraft.Classes.AuthServer> authServers)
    {
        var options = new FAOverlayDialogOptions
        {
            Mode = FADialogMode.None,
            Buttons = FADialogButton.None,
            CanLightDismiss = false,
            CanDragMove = true,
            IsCloseButtonVisible = false,
            CanResize = false,
            VerticalAnchor = FAVerticalPosition.Top,
            VerticalOffset = 110
        };

        var result = await FAOverlayDialog
            .ShowCustomAsync<SelectAccountType, SelectAccountTypeViewModel, SelectAccountTypeResult>(
                new SelectAccountTypeViewModel(), hostId, options);

        if (result?.Action != SelectAccountTypeAction.Select || result.SelectedServer == null) return null;

        if (result.SelectedServer.AuthType == AccountType.Bedrock)
        {
            var bedrockAccount = await Bedrock(hostId);
            return bedrockAccount == null ? null : new AccountAdditionResult([], bedrockAccount);
        }

        var accounts = await HandleAccountType(result.SelectedServer, authServers, hostId);

        if (accounts == null || accounts.Length == 0 || accounts.All(a => a == null)) return null;

        var validAccounts = accounts.Where(a => a != null).ToArray();
        var viewResult = await FAOverlayDialog.ShowCustomAsync<ViewResult, ViewResultViewModel, object>(
            new ViewResultViewModel(new ObservableCollection<MinecraftAccount>(validAccounts)),
            hostId, options);

        if (viewResult is ObservableCollection<MinecraftAccount> resultAccounts)
            return new AccountAdditionResult(resultAccounts.ToArray(), null);

        return null;
    }

    private static async Task<MinecraftAccount[]?> HandleAccountType(Minecraft.Classes.AuthServer authServer,
        ObservableCollection<Minecraft.Classes.AuthServer> authServers, string? hostId)
    {
        var options = new FAOverlayDialogOptions
        {
            Mode = FADialogMode.None,
            Buttons = FADialogButton.None,
            CanLightDismiss = false,
            CanDragMove = true,
            IsCloseButtonVisible = false,
            CanResize = false,
            VerticalAnchor = FAVerticalPosition.Top,
            VerticalOffset = 110
        };

        return authServer.AuthType switch
        {
            AccountType.Offline => await Offline(hostId, options),
            AccountType.Microsoft => await Microsoft(hostId, options),
            AccountType.Yggdrasil => await Yggdrasil(hostId, options, authServers),
            _ => null
        };
    }

    public static async Task<MinecraftAccount[]?> Offline(string? hostId, FAOverlayDialogOptions options)
    {
        var result = await FAOverlayDialog.ShowCustomAsync<Offline, OfflineAccountViewModel, MinecraftAccount>(
            new OfflineAccountViewModel(), hostId, options);

        return [result];
    }

    public static async Task<MinecraftAccount[]?> Microsoft(string? hostId, FAOverlayDialogOptions options)
    {
        var result = await FAOverlayDialog.ShowCustomAsync<Microsoft, MicrosoftAccountViewModel, object>(
            new MicrosoftAccountViewModel(), hostId, options);

        if (result is "retry") return await Microsoft(hostId, options);

        return [result as MinecraftAccount];
    }

    public static async Task<MinecraftAccount[]?> Yggdrasil(string? hostId, FAOverlayDialogOptions options,
        ObservableCollection<Minecraft.Classes.AuthServer> authServers)
    {
        var result = await FAOverlayDialog.ShowCustomAsync<Yggdrasil, YggdrasilAccountViewModel, MinecraftAccount[]>(
            new YggdrasilAccountViewModel(authServers, hostId), hostId, options);

        if (result == null) return null;

        foreach (var account in result)
        {
            var host = Uri.TryCreate(account.YggdrasilServerUrl, UriKind.Absolute, out var uriResult)
                ? uriResult.Host
                : "";
            account.AccountNote = host;
            account.CreateAt = DateTime.Now;
            account.LastRefreshTime = DateTime.Now;
        }

        // 若登录的是 LittleSkin 验证服务器，且已配置 OAuth client_id，
        // 则自动引导用户通过设备代码流授权，把其 LittleSkin 衣柜同步进皮肤库。
        if (result.Any(account => LittleSkinSettings.IsLittleSkinUrl(account.YggdrasilServerUrl)) &&
            !string.IsNullOrWhiteSpace(LittleSkinSettings.ClientId))
        {
            await LittleSkinSync.ShowAndSync(hostId);
        }

        return result;
    }
}

public sealed record AccountAdditionResult(
    IReadOnlyList<MinecraftAccount> JavaAccounts,
    BedrockAccount? BedrockAccount);