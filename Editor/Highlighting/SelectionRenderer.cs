using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AXamlIDE.Editor.CodeLens;

namespace AXamlIDE.Editor.Highlighting;

/// <summary>
/// Draws the selection in place of AvaloniaEdit's own selection layer (which is internal, so it is kept but given a
/// transparent brush): the same shape, but not over a code lens's band above its line (<see cref="CodeLensSpace"/>).
/// A selected line break is drawn a space wide past the end of its line (as Visual Studio, VS Code and Rider do);
/// AvaloniaEdit draws it zero wide, so selecting from the end of a line to the start of the next showed one pixel.
/// TextMateController sets the brush from the theme.
/// </summary>
public sealed class SelectionRenderer(TextArea textArea) : IBackgroundRenderer
{
    public IBrush? Brush
    {
        get;
        set
        {
            field = value;
            textArea.TextView.InvalidateLayer(Layer);   // a theme change: redraw with the new colour
        }
    }

    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Brush is null || !textView.VisualLinesValid)
            return;

        // As AvaloniaEdit's SelectionLayer does, but each rectangle trimmed before it's joined into the shape.
        var builder = new BackgroundGeometryBuilder
        {
            AlignToWholePixels = true,
            BorderThickness = textArea.SelectionBorder?.Thickness ?? 0,
            ExtendToFullWidthAtLineEnd = textArea.Selection.EnableVirtualSpace,
            CornerRadius = textArea.SelectionCornerRadius
        };
        foreach (var segment in textArea.Selection.Segments)
        {
            var lineBreaks = builder.ExtendToFullWidthAtLineEnd ? [] : SelectedLineBreaks(textView, segment);
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment, builder.ExtendToFullWidthAtLineEnd))
                builder.AddRectangle(textView, CodeLensSpace.Trim(textView, WidenAtLineBreak(textView, rect, lineBreaks)));
        }

        if (builder.CreateGeometry() is { } geometry)
            drawingContext.DrawGeometry(Brush, textArea.SelectionBorder, geometry);
    }

    /// <summary>
    /// Where each line break in the segment is, as the end of its line's last row (text view coordinates):
    /// the row's top and bottom, and the x the line's text ends at.
    /// </summary>
    private static List<(double Top, double Bottom, double X)> SelectedLineBreaks(TextView textView, ISegment segment)
    {
        var breaks = new List<(double, double, double)>();
        var scroll = textView.ScrollOffset;
        foreach (var visualLine in textView.VisualLines)
        {
            var line = visualLine.LastDocumentLine;
            if (line.DelimiterLength == 0 || segment.Offset > line.EndOffset || segment.EndOffset <= line.EndOffset)
                continue;   // the last line (no break), or its break isn't selected
            var row = visualLine.TextLines[^1];
            var top = visualLine.GetTextLineVisualYPosition(row, VisualYPosition.LineTop) - scroll.Y;
            var x = visualLine.GetTextLineVisualXPosition(row, visualLine.VisualLength) - scroll.X;
            breaks.Add((top, top + row.Height, x));
        }
        return breaks;
    }

    /// <summary>
    /// The rectangle reaching a space past a selected line break, if it reaches the break: one ending there, or the
    /// sliver AvaloniaEdit draws (EmptyLineSelectionWidth) for an empty line or a selection starting at the line end.
    /// </summary>
    private static Rect WidenAtLineBreak(TextView textView, Rect rect, List<(double Top, double Bottom, double X)> lineBreaks)
    {
        var middle = rect.Center.Y;
        foreach (var (top, bottom, x) in lineBreaks)
        {
            var right = x + textView.WideSpaceWidth;
            if (middle >= top && middle <= bottom && rect.Right >= x - 0.5 && rect.Left <= x + 0.5 && rect.Right < right)
                return rect.WithWidth(right - rect.Left);
        }
        return rect;
    }
}
