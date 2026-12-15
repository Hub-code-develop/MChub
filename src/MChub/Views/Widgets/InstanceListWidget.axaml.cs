using FluentAvalonia.UI.Controls;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MChub.Core.Const;
using MChub.Core.Minecraft.Classes;
using MChub.Core.Minecraft.Instance;
using MChub.Core.Module.Widgets;
using MChub.Localization;
using MChub.ViewModels;
using MChub.Views.Components.Operations.OpenFile;
using MChub.Views.Pages.DownloadPages;
using TioUi.Common;
using TioUi.Common.Extensions;
using TioUi.Controls;
using NewMinecraftFolderViewModel = MChub.Views.Components.Operations.OpenFile.NewMinecraftFolderViewModel;

namespace MChub.Views.Widgets;

public partial class InstanceListWidget : IWidgetContent
{
    private InstanceListWidgetViewModel _viewModel;

    public InstanceListWidget() : this(new WidgetCellSize(6, 3))
    {
    }

    public InstanceListWidget(WidgetCellSize size)
    {
        Size = size;
        InitializeComponent();
        _viewModel = CreateViewModel();
        DataContext = _viewModel;
        EmptyText.Text = WidgetsLanguageManager.Instance.contextmenu_noInstances.CurrentValue();
        AddHandler(InstanceCard.FavoriteChangedEvent, OnFavoriteChanged);
        AddHandler(InstanceListToolbar.RefreshRequestedEvent, OnRefreshRequested);
        AddHandler(InstanceListToolbar.ImportModpackRequestedEvent, OnImportModpackRequested);
        AddHandler(InstanceListToolbar.AddFolderRequestedEvent, OnAddFolderRequested);
        AddHandler(InstanceListToolbar.CreateInstanceRequestedEvent, OnCreateInstanceRequested);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        if (_viewModel.IsDisposed)
        {
            _viewModel = CreateViewModel();
            DataContext = _viewModel;
        }
        _viewModel.ApplyFilterAndSort();
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        _viewModel?.Dispose();
    }

    private static InstanceListWidgetViewModel CreateViewModel()
    {
        var viewModel = new InstanceListWidgetViewModel();
        viewModel.SelectedSortOption = viewModel.SortOptions.FirstOrDefault(option =>
            option.SortType == Data.ConfigEntry.DefaultInstanceSortType);
        return viewModel;
    }

    private void OnFavoriteChanged(object? sender, RoutedEventArgs e) => _viewModel.ApplyFilterAndSort();

    private void OnRefreshRequested(object? sender, RoutedEventArgs e)
    {
        InstanceManager.Instance.RefreshAll(Data.ConfigEntry.MinecraftFolders);
        _viewModel.ApplyFilterAndSort();
    }

    private async void OnImportModpackRequested(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = CommonLanguageManager.Instance.modpack_importTitle.CurrentValue(),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(CommonLanguageManager.Instance.modpack_fileType.CurrentValue())
                {
                    Patterns = ["*.mrpack", "*.zip"]
                }
            ]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
            _ = ModpackInstallation.TryInstallFromPath(topLevel, path);
    }

    private async void OnAddFolderRequested(object? sender, RoutedEventArgs e)
    {
        var result = await FAOverlayDialog
            .ShowCustomAsync<NewMinecraftFolder, NewMinecraftFolderViewModel, MinecraftFolderEntry>(
                new NewMinecraftFolderViewModel(Data.ConfigEntry.MinecraftFolders
                    .Select(folder => folder.FolderPath).ToList()), this.TryGetHostId(), new FAOverlayDialogOptions
                {
                    Mode = FADialogMode.None,
                    Buttons = FADialogButton.None,
                    CanLightDismiss = false,
                    CanDragMove = true,
                    IsCloseButtonVisible = false,
                    CanResize = false,
                    VerticalOffset = 110,
                    VerticalAnchor = FAVerticalPosition.Top
                });
        if (result != null)
            Data.ConfigEntry.MinecraftFolders.Add(result);
    }

    private async void OnCreateInstanceRequested(object? sender, RoutedEventArgs e)
    {
        await FAOverlayDialog.ShowCustomAsync<CreateInstanceDialog, CreateInstanceDialogViewModel, bool>(
            new CreateInstanceDialogViewModel(), this.TryGetHostId(), new FAOverlayDialogOptions
            {
                Buttons = FADialogButton.None,
                CanLightDismiss = false,
                CanDragMove = true,
                CanResize = false,
                IsCloseButtonVisible = false
            });
    }
}

internal sealed class InstanceListWidgetViewModel : InstanceListViewModelBase
{
    public bool IsDisposed { get; private set; }

    public override void Dispose()
    {
        base.Dispose();
        IsDisposed = true;
    }
}
