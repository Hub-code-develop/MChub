using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;

using MChub.Fluent.Controls;
namespace MChub.Fluent.Controls;

/// <summary>
/// Fluent navigation list. Replaces TioUi's FluentNavMenu with a native
/// <see cref="TreeView"/>, keeping SelectedItem / Items / SelectionChanged so
/// existing navigation code-behind keeps working unchanged.
/// </summary>
public class FluentNavMenu : TreeView
{
}

/// <summary>
/// Fluent navigation item built on <see cref="TreeViewItem"/>. Preserves the
/// TioUi surface used across MChub: Header, Icon, Command, CommandParameter,
/// Tag, IsSelected, Items and the collapse state (IsVerticalCollapsed).
/// </summary>
public class FluentNavMenuItem : TreeViewItem
{
    private static readonly StyledProperty<object?> IconProperty =
        AvaloniaProperty.Register<FluentNavMenuItem, object?>(nameof(Icon));

    private static readonly StyledProperty<object?> TagProperty =
        AvaloniaProperty.Register<FluentNavMenuItem, object?>(nameof(Tag));

    private static readonly StyledProperty<System.Windows.Input.ICommand?> CommandProperty =
        AvaloniaProperty.Register<FluentNavMenuItem, System.Windows.Input.ICommand?>(nameof(Command));

    private static readonly StyledProperty<object?> CommandParameterProperty =
        AvaloniaProperty.Register<FluentNavMenuItem, object?>(nameof(CommandParameter));

    /// <summary>Mirrors TioUi's collapse flag; inverse of <see cref="TreeViewItem.IsExpanded"/>.</summary>
    public static readonly StyledProperty<bool> IsVerticalCollapsedProperty =
        AvaloniaProperty.Register<FluentNavMenuItem, bool>(nameof(IsVerticalCollapsed), default,
            defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    private bool _syncing;

    public FluentNavMenuItem()
    {
        Tapped += OnTapped;
    }

    public object? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public new object? Tag
    {
        get => GetValue(TagProperty);
        set => SetValue(TagProperty, value);
    }

    public System.Windows.Input.ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public object? CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
    }

    public bool IsVerticalCollapsed
    {
        get => GetValue(IsVerticalCollapsedProperty);
        set => SetValue(IsVerticalCollapsedProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (_syncing) return;

        if (change.Property == IsVerticalCollapsedProperty)
        {
            _syncing = true;
            try { IsExpanded = !change.GetNewValue<bool>(); }
            finally { _syncing = false; }
        }
        else if (change.Property == IsExpandedProperty)
        {
            _syncing = true;
            try { IsVerticalCollapsed = !change.GetNewValue<bool>(); }
            finally { _syncing = false; }
        }
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        var command = Command;
        if (command?.CanExecute(CommandParameter) == true)
            command.Execute(CommandParameter);
    }
}
