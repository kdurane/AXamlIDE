using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using AvaloniaEdit.Rendering;

namespace AXamlIDE.Editor;

/// <summary>
/// An inline object that makes its line taller with an empty band above or below the code: a code lens
/// (CodeLens/CodeLensControl) above, or the space a side-by-side diff leaves opposite the other side's lines
/// (Diff/DiffSpacer). Its baseline is <see cref="Above"/> plus the text's, so the code stays on its own row.
/// </summary>
public interface ILineBand
{
    /// <summary>How much of the top of the line is band rather than code.</summary>
    double Above { get; }

    /// <summary>How much of the bottom of the line is band rather than code.</summary>
    double Below { get; }
}

/// <summary>
/// A band (<see cref="ILineBand"/>) makes its line taller, but highlights (selection, caret, current line,
/// occurrences...) should only cover the code. These give the bands' heights and trim them off a rectangle.
/// </summary>
public static class LineBands
{
    /// <summary>How much of the top of this visual line is band rather than code (0 when it has none).</summary>
    public static double Above(VisualLine line) => Bands(line).Sum(band => band.Above);

    /// <summary>How much of the bottom of this visual line is band rather than code (0 when it has none).</summary>
    public static double Below(VisualLine line) => Bands(line).Sum(band => band.Below);

    private static System.Collections.Generic.IEnumerable<ILineBand> Bands(VisualLine line)
        => line.Elements.OfType<InlineObjectElement>().Select(element => element.Element).OfType<ILineBand>();

    /// <summary>A highlight rectangle (in text view coordinates) with the bands cut off its top and bottom.</summary>
    public static Rect Trim(TextView textView, Rect rect)
    {
        var line = textView.GetVisualLineFromVisualTop(rect.Top + textView.VerticalOffset);
        if (line is null)
            return rect;
        var lineTop = line.VisualTop - textView.VerticalOffset;
        var above = Above(line);
        var below = Below(line);
        if (above > 0 && rect.Top <= lineTop + 0.5)   // not a wrapped second row (the band is only on the first)
            rect = new Rect(rect.X, rect.Y + above, rect.Width, Math.Max(0, rect.Height - above));
        var codeBottom = lineTop + line.Height - below;
        if (below > 0 && rect.Bottom > codeBottom + 0.5)
            rect = new Rect(rect.X, rect.Y, rect.Width, Math.Max(0, codeBottom - rect.Y));
        return rect;
    }

    /// <summary>
    /// Where the code's baseline is, from the top of an inline object in the text view. AvaloniaEdit puts inline
    /// objects at the top of their line, ignoring their baseline (TextView.ArrangeOverride), and a line with a band
    /// above is taller with the code lower down: there an inline object has to draw further down than its bounds.
    /// </summary>
    public static double CodeBaseline(TextView textView, Control inlineObject)
    {
        var top = inlineObject.Bounds.Top + textView.ScrollOffset.Y;   // in document coordinates, as visual lines count
        if (textView.GetVisualLineFromVisualTop(top + 1) is { } visualLine)
            foreach (var textLine in visualLine.TextLines)
                if (Math.Abs(visualLine.GetTextLineVisualYPosition(textLine, VisualYPosition.LineTop) - top) < 1)
                    return textLine.Baseline;
        return textView.DefaultBaseline;
    }
}
