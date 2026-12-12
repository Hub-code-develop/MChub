using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

using MChub.Fluent.Controls;
namespace MChub.Fluent.Controls;

/// <summary>Fluent button with an optional leading icon, replacing TioUi's IconButton.</summary>
public class FluentIconButton : Button
{
    public static readonly StyledProperty<object?> IconProperty =
        AvaloniaProperty.Register<FluentIconButton, object?>(nameof(Icon));

    public object? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }
}

/// <summary>
/// Fluent selection list built on native <see cref="ListBox"/>. The TioUi
/// Indicator property is kept (ignored) so existing XAML stays valid.
/// </summary>
public class FluentSelectionList : ListBox
{
    public static readonly StyledProperty<object?> IndicatorProperty =
        AvaloniaProperty.Register<FluentSelectionList, object?>(nameof(Indicator));

    public object? Indicator
    {
        get => GetValue(IndicatorProperty);
        set => SetValue(IndicatorProperty, value);
    }
}

/// <summary>Fluent expander, replacing TioUi's FluentExpander.</summary>
public class FluentExpander : Expander
{
    public static readonly StyledProperty<double> HeaderHeightProperty =
        AvaloniaProperty.Register<FluentExpander, double>(nameof(HeaderHeight), double.NaN);

    public static readonly StyledProperty<Thickness> HeaderPaddingProperty =
        AvaloniaProperty.Register<FluentExpander, Thickness>(nameof(HeaderPadding));

    public static readonly StyledProperty<double> IconWidthProperty =
        AvaloniaProperty.Register<FluentExpander, double>(nameof(IconWidth), double.NaN);

    public static readonly StyledProperty<double> IconHeightProperty =
        AvaloniaProperty.Register<FluentExpander, double>(nameof(IconHeight), double.NaN);

    public static readonly StyledProperty<Thickness> IconMarginProperty =
        AvaloniaProperty.Register<FluentExpander, Thickness>(nameof(IconMargin));

    public double HeaderHeight
    {
        get => GetValue(HeaderHeightProperty);
        set => SetValue(HeaderHeightProperty, value);
    }

    public Thickness HeaderPadding
    {
        get => GetValue(HeaderPaddingProperty);
        set => SetValue(HeaderPaddingProperty, value);
    }

    public double IconWidth
    {
        get => GetValue(IconWidthProperty);
        set => SetValue(IconWidthProperty, value);
    }

    public double IconHeight
    {
        get => GetValue(IconHeightProperty);
        set => SetValue(IconHeightProperty, value);
    }

    public Thickness IconMargin
    {
        get => GetValue(IconMarginProperty);
        set => SetValue(IconMarginProperty, value);
    }
}
