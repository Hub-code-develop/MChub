namespace MChub.Fluent.Controls;

/// <summary>
/// Scroll mode used by <see cref="FluentScrollView"/>. Mirrors TioUi's ScrollMode
/// so code-behind assignments keep compiling after the UI migration.
/// </summary>
public enum ScrollMode
{
    Disabled,
    Automatic,
    Enabled
}
