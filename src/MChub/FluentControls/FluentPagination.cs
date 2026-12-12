using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Windows.Input;

namespace MChub.Fluent.Controls;

/// <summary>
/// Fluent pagination strip built on a native StackPanel, replacing TioUi's
/// Pagination. Keeps CurrentPage / TotalCount / PageSize / Command contract.
/// </summary>
public class FluentPagination : StackPanel
{
    public static readonly StyledProperty<int?> CurrentPageProperty =
        AvaloniaProperty.Register<FluentPagination, int?>(nameof(CurrentPage), default,
            defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<FluentPagination, ICommand?>(nameof(Command));

    public static readonly StyledProperty<object?> CommandParameterProperty =
        AvaloniaProperty.Register<FluentPagination, object?>(nameof(CommandParameter));

    public static readonly StyledProperty<int> TotalCountProperty =
        AvaloniaProperty.Register<FluentPagination, int>(nameof(TotalCount));

    public static readonly StyledProperty<int> PageSizeProperty =
        AvaloniaProperty.Register<FluentPagination, int>(nameof(PageSize), 20);

    public int? CurrentPage
    {
        get => GetValue(CurrentPageProperty);
        set => SetValue(CurrentPageProperty, value);
    }

    public ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public object? CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
    }

    public int TotalCount
    {
        get => GetValue(TotalCountProperty);
        set => SetValue(TotalCountProperty, value);
    }

    public int PageSize
    {
        get => GetValue(PageSizeProperty);
        set => SetValue(PageSizeProperty, value);
    }

    public int PageCount => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));

    public FluentPagination()
    {
        Orientation = Avalonia.Layout.Orientation.Horizontal;
        Spacing = 4;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;

        var prev = new Button { Content = "‹", Width = 32, Height = 32 };
        prev.Click += (_, _) => GoTo((CurrentPage ?? 1) - 1);
        Children.Add(prev);

        var label = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(6, 0) };
        label.Bind(TextBlock.TextProperty, this.GetBindingObservable(CurrentPageProperty, page => $"{page ?? 1} / {PageCount}"));
        Children.Add(label);

        var next = new Button { Content = "›", Width = 32, Height = 32 };
        next.Click += (_, _) => GoTo((CurrentPage ?? 1) + 1);
        Children.Add(next);
    }

    private void GoTo(int page)
    {
        if (page < 1 || page > PageCount) return;
        CurrentPage = page;
        var parameter = CommandParameter ?? page;
        if (Command?.CanExecute(parameter) == true)
            Command.Execute(parameter);
    }
}
