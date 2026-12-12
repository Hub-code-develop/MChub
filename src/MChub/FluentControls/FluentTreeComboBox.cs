using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace MChub.Fluent.Controls;

/// <summary>
/// Combo item used by <see cref="FluentTreeComboBox"/>. Adds the collapse and
/// selectable flags that TioUi's TreeComboBoxItem exposed.
/// </summary>
public class FluentTreeComboBoxItem : ComboBoxItem
{
    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<FluentTreeComboBoxItem, bool>(nameof(IsExpanded), true);

    public static readonly StyledProperty<bool> IsSelectableProperty =
        AvaloniaProperty.Register<FluentTreeComboBoxItem, bool>(nameof(IsSelectable), true);

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public bool IsSelectable
    {
        get => GetValue(IsSelectableProperty);
        set => SetValue(IsSelectableProperty, value);
    }
}

/// <summary>
/// Fluent hierarchical combo box built on native <see cref="ComboBox"/>.
/// Keeps TioUi's TreeComboBox surface (ItemsSource / ItemTemplate /
/// SelectedItemTemplate / SelectedItem) while using Fluent dropdown visuals.
/// </summary>
public class FluentTreeComboBox : ComboBox
{
    public static readonly StyledProperty<IDataTemplate?> SelectedItemTemplateProperty =
        AvaloniaProperty.Register<FluentTreeComboBox, IDataTemplate?>(nameof(SelectedItemTemplate));

    public IDataTemplate? SelectedItemTemplate
    {
        get => GetValue(SelectedItemTemplateProperty);
        set => SetValue(SelectedItemTemplateProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SelectedItemTemplateProperty)
            SelectionBoxItemTemplate = change.GetNewValue<IDataTemplate?>();
    }
}
