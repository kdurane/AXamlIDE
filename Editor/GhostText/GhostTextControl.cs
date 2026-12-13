using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering;
using AvaloniaEdit.Rendering;
using AXamlIDE.Views;

namespace AXamlIDE.Editor.GhostText;

/// <summary>
/// A suggestion drawn in the line as code would be (same font and size) but faded, as Rider and Visual Studio show
/// inline suggestions. A click on it goes to the text underneath.
/// </summary>
internal sealed class GhostTextControl : Control, ICustomHitTest
{
    private readonly FormattedText _text;
    private readonly double _lineHeight;
    private readonly double _baseline;

    public GhostTextControl(string text, TextView textView, FontFamily font, double fontSize)
    {
        _lineHeight = textView.DefaultLineHeight;
        _baseline = textView.DefaultBaseline;
        _text = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(font), fontSize, null);
        TextBlock.SetBaselineOffset(this, _baseline);
    }

    protected override Size MeasureOverride(Size availableSize) => new(_text.WidthIncludingTrailingWhitespace, _lineHeight);

    public bool HitTest(Point point) => false;

    public override void Render(DrawingContext context)
    {
        _text.SetForegroundBrush(ThemeBrushes.Get("InlayHintForegroundBrush") ?? Brushes.Gray);
        context.DrawText(_text, new Point(0, _baseline - _text.Baseline));
    }
}
