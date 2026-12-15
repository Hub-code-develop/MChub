using FluentAvalonia.UI.Controls;
using System.Diagnostics;
using System.Windows.Input;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MChub.Core.Module.LittleSkin;
using MChub.Core.Module.SkinLibrary;
using MChub.Localization;
using TioUi.Common;
using TioUi.Common.Interfaces;
using TioUi.Controls;

namespace MChub.Views.Components.Operations.Account;

public partial class LittleSkinSync : UserControl
{
    public LittleSkinSync()
    {
        InitializeComponent();
    }

    /// <summary>弹出 LittleSkin 授权同步对话框，完成后返回导入的皮肤数量（取消/失败返回 null）。</summary>
    public static async Task<int?> ShowAndSync(string? hostId)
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
        return await FAOverlayDialog.ShowCustomAsync<LittleSkinSync, LittleSkinSyncViewModel, int?>(
            new LittleSkinSyncViewModel(), hostId, options);
    }
}

public partial class LittleSkinSyncViewModel : ObservableObject, IDialogContext
{
    private readonly CancellationTokenSource _cts = new();

    public LittleSkinSyncViewModel()
    {
        OpenBrowserCommand = new RelayCommand(OpenBrowser, () => CanOpenBrowser);
        CancelCommand = new RelayCommand(Cancel);
        DoneCommand = new RelayCommand(Done, () => CanDone);

        _ = RunAsync();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenBrowser))]
    public partial string AuthorizationUri { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    public partial bool IsBusy { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDone))]
    public partial bool IsComplete { get; set; }

    [ObservableProperty]
    public partial string ProgressText { get; set; } = string.Empty;

    public ICommand OpenBrowserCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand DoneCommand { get; }

    public bool CanOpenBrowser => !string.IsNullOrWhiteSpace(AuthorizationUri) && IsBusy;
    public bool CanCancel => IsBusy;
    public bool CanDone => IsComplete;

    /// <summary>在保存的导入发生前被覆盖；对话框结果返回导入的皮肤数量。</summary>
    public int ImportedCount { get; private set; }

    public void Close()
    {
        RequestClose?.Invoke(this, null);
    }

    public event EventHandler<object?>? RequestClose;

    private async Task RunAsync()
    {
        using var auth = LittleSkinOAuthService.Instance.StartAuthorization(
            LittleSkinSettings.Scopes, out var startError);

        if (auth is null)
        {
            ProgressText = startError ??
                           CommonLanguageManager.Instance.littleskin_errorClientId.CurrentValue();
            IsBusy = false;
            return;
        }

        AuthorizationUri = auth.AuthorizationUri;
        StatusText = CommonLanguageManager.Instance.littleskin_waitingAuth.CurrentValue();
        ProgressText = string.Empty;
        OpenBrowser();

        try
        {
            var token = await auth.WaitForTokenAsync(_cts.Token);
            if (string.IsNullOrWhiteSpace(token))
            {
                ProgressText = CommonLanguageManager.Instance.littleskin_cancelled.CurrentValue();
                IsBusy = false;
                return;
            }

            StatusText = CommonLanguageManager.Instance.littleskin_fetchingSkins.CurrentValue();
            var closet = await LittleSkinClosetService.Instance.ListClosetAsync(token, _cts.Token);
            ImportedCount = await ImportSkinsAsync(closet);
            ProgressText = string.Format(
                CommonLanguageManager.Instance.littleskin_importedFormat.CurrentValue(), ImportedCount);
            StatusText = string.Empty;
            IsBusy = false;
            IsComplete = true;
        }
        catch (OperationCanceledException)
        {
            ProgressText = CommonLanguageManager.Instance.littleskin_cancelled.CurrentValue();
            IsBusy = false;
        }
        catch (Exception ex)
        {
            ProgressText = CommonLanguageManager.Instance.littleskin_error.CurrentValue() + ex.Message;
            IsBusy = false;
        }
    }

    private async Task<int> ImportSkinsAsync(List<LittleSkinSkinItem> closet)
    {
        if (closet.Count == 0)
            return 0;

        var imported = 0;
        var index = 0;
        foreach (var item in closet)
        {
            index++;
            ProgressText = string.Format(
                CommonLanguageManager.Instance.littleskin_downloadingFormat.CurrentValue(), index, closet.Count);
            var bytes = await LittleSkinClosetService.Instance.DownloadTextureAsync(item.TextureHash, _cts.Token);
            if (bytes is { Length: > 0 } &&
                SkinLibraryService.Instance.Import(bytes, item.Model) != null)
            {
                imported++;
            }
        }

        return imported;
    }

    private void OpenBrowser()
    {
        if (string.IsNullOrWhiteSpace(AuthorizationUri))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(AuthorizationUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ProgressText = CommonLanguageManager.Instance.littleskin_openBrowserFailed.CurrentValue() + ex.Message;
        }
    }

    private void Cancel()
    {
        _cts.Cancel();
        RequestClose?.Invoke(this, null);
    }

    private void Done()
    {
        RequestClose?.Invoke(this, ImportedCount);
    }
}