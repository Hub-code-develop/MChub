using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace MChub.Fluent.Controls;

/// <summary>Label placement for <see cref="FluentForm"/> / <see cref="FluentDescriptions"/>.</summary>
public enum FluentLabelPosition
{
    Top,
    Left
}

/// <summary>Fluent form container, replacing TioUi's Form (StackPanel-based).</summary>
public class FluentForm : StackPanel
{
    public static readonly StyledProperty<FluentLabelPosition> LabelPositionProperty =
        AvaloniaProperty.Register<FluentForm, FluentLabelPosition>(nameof(LabelPosition), FluentLabelPosition.Top);

    public FluentLabelPosition LabelPosition
    {
        get => GetValue(LabelPositionProperty);
        set => SetValue(LabelPositionProperty, value);
    }
}

/// <summary>A labelled form row, replacing TioUi's FormItem (HeaderedContentControl-based).</summary>
public class FluentFormItem : HeaderedContentControl
{
    public static readonly StyledProperty<object?> LabelProperty =
        AvaloniaProperty.Register<FluentFormItem, object?>(nameof(Label));

    public object? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }
}

/// <summary>Fluent key/value group, replacing TioUi's Descriptions.</summary>
public class FluentDescriptions : StackPanel
{
    public static readonly StyledProperty<FluentLabelPosition> LabelPositionProperty =
        AvaloniaProperty.Register<FluentDescriptions, FluentLabelPosition>(nameof(LabelPosition), FluentLabelPosition.Top);

    public FluentLabelPosition LabelPosition
    {
        get => GetValue(LabelPositionProperty);
        set => SetValue(LabelPositionProperty, value);
    }
}

/// <summary>A labelled key/value row, replacing TioUi's DescriptionsItem.</summary>
public class FluentDescriptionsItem : HeaderedContentControl
{
    public static readonly StyledProperty<object?> LabelProperty =
        AvaloniaProperty.Register<FluentDescriptionsItem, object?>(nameof(Label));

    public object? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }
}
