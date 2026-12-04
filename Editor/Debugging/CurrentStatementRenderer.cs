using System;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using AXamlIDE.Editor.CodeLens;
using AXamlIDE.Views;

namespace AXamlIDE.Editor.Debugging;

/// <summary>
/// Highlights the paused statement, as Visual Studio does: yellow for the current statement, green when another
/// frame is picked in the Call Stack (theme keys editor.stackFrameHighlightBackground and
/// editor.focusedStackFrameHighlightBackground). With the debugger's columns (<see cref="Span"/>) only the part
/// that's running is marked, so a stop in a lambda shows its body, not the whole line; without them, the line.
/// Set <see cref="Statement"/> and <see cref="Span"/> and redraw the background layer.
/// </summary>
public sealed class CurrentStatementRenderer : IBackgroundRenderer
{
    /// <summary>The line (1-based) and whether it's the top frame's; null for none.</summary>
    public (int Line, bool IsTop)? Statement { get; set; }

    /// <summary>Where on <see cref="Statement"/>'s line it starts, and where it ends (from 1, end exclusive); null for the whole line.</summary>
    public (int Column, int EndLine, int EndColumn)? Span { get; set; }

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Statement is not { } statement || !textView.VisualLinesValid || textView.Document is not { } document
            || statement.Line < 1 || statement.Line > document.LineCount)
            return;

        var brush = ThemeBrushes.Get(statement.IsTop ? "StackFrameHighlightBrush" : "FocusedStackFrameHighlightBrush");
        if (brush is null)
            return;

        if (SpanSegment(document, statement.Line) is { } segment)
        {
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                drawingContext.FillRectangle(brush, CodeLensSpace.Trim(textView, rect));
            return;
        }

        var line = document.GetLineByNumber(statement.Line);
        foreach (var visualLine in textView.VisualLines)
        {
            if (visualLine.FirstDocumentLine.LineNumber > line.LineNumber || visualLine.LastDocumentLine.LineNumber < line.LineNumber)
                continue;

            var lens = CodeLensSpace.Above(visualLine);
            var top = visualLine.VisualTop - textView.VerticalOffset + lens;
            drawingContext.FillRectangle(brush, new Rect(0, top, textView.Bounds.Width, visualLine.Height - lens));
        }
    }

    /// <summary>The text <see cref="Span"/> covers, kept inside the document; null when there's no usable span.</summary>
    private TextSegment? SpanSegment(TextDocument document, int line)
    {
        if (Span is not { Column: > 0 } span)
            return null;
        var endLine = span.EndLine >= line && span.EndLine <= document.LineCount ? span.EndLine : line;
        var first = document.GetLineByNumber(line);
        var last = document.GetLineByNumber(endLine);
        var start = first.Offset + Math.Min(span.Column - 1, first.Length);
        var end = span.EndColumn > 0 ? last.Offset + Math.Min(span.EndColumn - 1, last.Length) : last.EndOffset;
        return end > start ? new TextSegment { StartOffset = start, EndOffset = end } : null;
    }
}
