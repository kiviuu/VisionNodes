using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using VisionNodes.Core.Help;

namespace VisionNodes.App.Controls;

/// <summary>
/// <c>controls:InlineMarkup.Text="{Binding Text}"</c> on a TextBlock: shows "**bold**" and "`code`" formatted.
/// </summary>
/// <remarks>
/// <para>
/// An ATTACHED property: a property that one class (here InlineMarkup) defines and any other control can
/// carry - like Grid.Row, which Grid defines but a Button sets. Avalonia stores the value on the TextBlock;
/// our change handler then rebuilds the TextBlock's Inlines.
/// </para>
/// <para>
/// Inlines are the "rich text" of a TextBlock: a list of Runs, each with its own font weight, font family
/// or background. TextBlock.Text cannot do that - it is one string in one style. Inlines are not easy to
/// bind from XAML, hence this small bridge: bind a plain string, get formatted runs.
/// </para>
/// </remarks>
public static class InlineMarkup
{
    private static readonly FontFamily Monospace = new("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono");
    private static readonly IBrush CodeBackground = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80));

    // A static class cannot be a generic type argument, so this overload takes the owner as a Type.
    public static readonly AttachedProperty<string?> TextProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, string?>("Text", typeof(InlineMarkup));

    static InlineMarkup()
    {
        // Runs whenever the attached value changes on ANY TextBlock (a class handler, not per instance).
        TextProperty.Changed.AddClassHandler<TextBlock>(OnTextChanged);
    }

    // XAML needs these two static accessors to set and read an attached property.
    public static string? GetText(TextBlock element) => element.GetValue(TextProperty);

    public static void SetText(TextBlock element, string? value) => element.SetValue(TextProperty, value);

    private static void OnTextChanged(TextBlock block, AvaloniaPropertyChangedEventArgs e)
    {
        var inlines = new InlineCollection();
        foreach (HelpSpan span in HelpPage.ParseInlines(e.NewValue as string ?? ""))
        {
            var run = new Run(span.Text);
            if (span.Bold)
            {
                run.FontWeight = FontWeight.SemiBold;
            }
            if (span.Code)
            {
                run.FontFamily = Monospace;
                run.Background = CodeBackground;
            }
            inlines.Add(run);
        }
        block.Inlines = inlines;
    }
}
