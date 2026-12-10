using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using AXamlIDE.Services.Git;
using AXamlIDE.Views;

namespace AXamlIDE.Editor.Diff;

/// <summary>
/// Colours whole lines of one side of a diff: removed lines on the left, added lines on the right
/// (a changed line counts as both), and the space left opposite the other side's lines (DiffSpacer's bands); in a
/// changed line, the words that changed get a stronger colour over that (as VS Code and Rider do). The brushes
/// are app resources (Styles/ThemeResources.axaml), so they follow the theme.
/// </summary>
public sealed class DiffLineRenderer(bool isLeftSide) : IBackgroundRenderer
{
    public DiffSideLayout Layout { get; set; } = DiffSideLayout.Plain(1);

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid)
            return;

        var filler = ThemeBrushes.Get("DiffFillerLineBrush");
        foreach (var line in textView.VisualLines)
        {
            var top = line.VisualTop - textView.VerticalOffset;
            var above = LineBands.Above(line);
            var below = LineBands.Below(line);
            if (filler is not null)
            {
                if (above > 0)
                    drawingContext.FillRectangle(filler, new Rect(0, top, textView.Bounds.Width, above));
                if (below > 0)
                    drawingContext.FillRectangle(filler, new Rect(0, top + line.Height - below, textView.Bounds.Width, below));
            }

            if (Layout.LineAt(line.FirstDocumentLine.LineNumber) is not { } diffLine || BrushFor(diffLine.Kind) is not { } brush)
                continue;
            drawingContext.FillRectangle(brush, new Rect(0, top + above, textView.Bounds.Width, line.Height - above - below));
            if (diffLine.ChangedSpans is { Count: > 0 } spans)
                DrawWords(textView, drawingContext, line, spans);
        }
    }

    private void DrawWords(TextView textView, DrawingContext drawingContext, VisualLine line, IReadOnlyList<DiffSpan> spans)
    {
        if (ThemeBrushes.Get(isLeftSide ? "DiffRemovedTextBrush" : "DiffInsertedTextBrush") is not { } brush)
            return;
        var documentLine = line.FirstDocumentLine;
        foreach (var span in spans)
        {
            var start = documentLine.Offset + Math.Min(span.Start, documentLine.Length);
            var end = documentLine.Offset + Math.Min(span.Start + span.Length, documentLine.Length);
            if (end <= start)
                continue;
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = start, EndOffset = end }))
                drawingContext.FillRectangle(brush, LineBands.Trim(textView, rect));
        }
    }

    private IBrush? BrushFor(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Removed => ThemeBrushes.Get("DiffRemovedLineBrush"),
        DiffLineKind.Added => ThemeBrushes.Get("DiffInsertedLineBrush"),
        DiffLineKind.Modified => ThemeBrushes.Get(isLeftSide ? "DiffRemovedLineBrush" : "DiffInsertedLineBrush"),
        DiffLineKind.Filler => ThemeBrushes.Get("DiffFillerLineBrush"),
        _ => null
    };
}
