using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace MChub.Fluent.Controls;

/// <summary>
/// Fluent scroll area built on native <see cref="ScrollViewer"/>. Preserves
/// TioUi's ScrollView surface (ScrollMode properties + Flat class).
/// </summary>
public class FluentScrollView : ScrollViewer
{
    public static readonly StyledProperty<ScrollMode> VerticalScrollModeProperty =
        AvaloniaProperty.Register<FluentScrollView, ScrollMode>(nameof(VerticalScrollMode), ScrollMode.Automatic);

    public static readonly StyledProperty<ScrollMode> HorizontalScrollModeProperty =
        AvaloniaProperty.Register<FluentScrollView, ScrollMode>(nameof(HorizontalScrollMode), ScrollMode.Automatic);

    public ScrollMode VerticalScrollMode
    {
        get => GetValue(VerticalScrollModeProperty);
        set => SetValue(VerticalScrollModeProperty, value);
    }

    public ScrollMode HorizontalScrollMode
    {
        get => GetValue(HorizontalScrollModeProperty);
        set => SetValue(HorizontalScrollModeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == VerticalScrollModeProperty)
            VerticalScrollBarVisibility = ToVisibility(change.GetNewValue<ScrollMode>());
        else if (change.Property == HorizontalScrollModeProperty)
            HorizontalScrollBarVisibility = ToVisibility(change.GetNewValue<ScrollMode>());
    }

    private static ScrollBarVisibility ToVisibility(ScrollMode mode) => mode switch
    {
        ScrollMode.Disabled => ScrollBarVisibility.Disabled,
        ScrollMode.Enabled => ScrollBarVisibility.Visible,
        _ => ScrollBarVisibility.Auto
    };
}
