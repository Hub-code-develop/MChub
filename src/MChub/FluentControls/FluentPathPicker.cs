using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using System.Windows.Input;

namespace MChub.Fluent.Controls;

/// <summary>Picker kind used by <see cref="FluentPathPicker"/>.</summary>
public enum FluentPickerType
{
    OpenFile,
    SaveFile,
    OpenFolder
}

/// <summary>
/// Fluent path picker built on a native Grid/TextBox/Button composition.
/// Preserves TioUi's PathPicker surface used by MChub.
/// </summary>
public class FluentPathPicker : Grid
{
    private readonly TextBox _textBox;
    private readonly Button _button;

    public static readonly StyledProperty<string?> PlaceholderTextProperty =
        AvaloniaProperty.Register<FluentPathPicker, string?>(nameof(PlaceholderText));

    public static readonly StyledProperty<string?> SelectedPathsTextProperty =
        AvaloniaProperty.Register<FluentPathPicker, string?>(nameof(SelectedPathsText), default,
            defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<FluentPathPicker, ICommand?>(nameof(Command));

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<FluentPathPicker, string?>(nameof(Title));

    public static readonly StyledProperty<object?> ButtonContentProperty =
        AvaloniaProperty.Register<FluentPathPicker, object?>(nameof(ButtonContent), "浏览");

    public static readonly StyledProperty<string?> FileFilterProperty =
        AvaloniaProperty.Register<FluentPathPicker, string?>(nameof(FileFilter));

    public static readonly StyledProperty<FluentPickerType> UsePickerTypeProperty =
        AvaloniaProperty.Register<FluentPathPicker, FluentPickerType>(nameof(UsePickerType), FluentPickerType.OpenFile);

    public FluentPathPicker()
    {
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        _textBox = new TextBox { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        _textBox.Bind(TextBox.TextProperty, this.GetBindingObservable(SelectedPathsTextProperty));
        _textBox.Bind(TextBox.WatermarkProperty, this.GetBindingObservable(PlaceholderTextProperty));
        Children.Add(_textBox);

        _button = new Button { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        _button.Bind(Button.ContentProperty, this.GetBindingObservable(ButtonContentProperty));
        _button.Click += OnPick;
        Grid.SetColumn(_button, 1);
        Children.Add(_button);
    }

    public string? PlaceholderText
    {
        get => GetValue(PlaceholderTextProperty);
        set => SetValue(PlaceholderTextProperty, value);
    }

    public string? SelectedPathsText
    {
        get => GetValue(SelectedPathsTextProperty);
        set => SetValue(SelectedPathsTextProperty, value);
    }

    public ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public object? ButtonContent
    {
        get => GetValue(ButtonContentProperty);
        set => SetValue(ButtonContentProperty, value);
    }

    public string? FileFilter
    {
        get => GetValue(FileFilterProperty);
        set => SetValue(FileFilterProperty, value);
    }

    public FluentPickerType UsePickerType
    {
        get => GetValue(UsePickerTypeProperty);
        set => SetValue(UsePickerTypeProperty, value);
    }

    private async void OnPick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null) return;

        if (UsePickerType == FluentPickerType.OpenFolder)
        {
            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Title ?? "选择文件夹"
            });
            if (folders.Count == 0) return;
            SelectedPathsText = folders[0].TryGetLocalPath() ?? folders[0].Path.ToString();
        }
        else
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Title ?? "选择文件",
                AllowMultiple = false
            });
            if (files.Count == 0) return;
            SelectedPathsText = files[0].TryGetLocalPath() ?? files[0].Path.ToString();
        }

        if (Command?.CanExecute(SelectedPathsText) == true)
            Command.Execute(SelectedPathsText);
    }
}
