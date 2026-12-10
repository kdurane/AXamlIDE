using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AXamlIDE.Services.Git;

namespace AXamlIDE.Editor.Diff;

/// <summary>
/// Line numbers for one side of a diff, beside the code rather than the space above it (DiffSpacer's bands, which
/// the editor's own line numbers would sit in), and none for an empty file's one line.
/// </summary>
public sealed class DiffLineNumberMargin : AbstractMargin
{
    private const double Padding = 8;

    public DiffSideLayout Layout
    {
        get;
        set
        {
            field = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    } = DiffSideLayout.Plain(1);

    public IBrush? Foreground
    {
        get;
        set
        {
            field = value;
            InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var largest = TextView?.Document?.LineCount ?? Layout.LineCount;
        var digits = Math.Max(2, largest.ToString(CultureInfo.InvariantCulture).Length);
        return new Size(Format(new string('9', digits)).Width + Padding * 2, 0);
    }

    public override void Render(DrawingContext context)
    {
        if (TextView is not { VisualLinesValid: true } view)
            return;

        foreach (var line in view.VisualLines)
        {
            var number = line.FirstDocumentLine.LineNumber;
            if (Layout.LineAt(number)?.Kind == DiffLineKind.Filler)
                continue;
            var text = Format(number.ToString(CultureInfo.InvariantCulture));
            context.DrawText(text, new Point(Bounds.Width - text.Width - Padding, line.VisualTop - view.VerticalOffset + LineBands.Above(line)));
        }
    }

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null)
        {
            oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
            oldTextView.DocumentChanged -= OnDocumentChanged;
        }
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null)
        {
            newTextView.VisualLinesChanged += OnVisualLinesChanged;
            newTextView.DocumentChanged += OnDocumentChanged;
        }
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    private void OnDocumentChanged(object? sender, EventArgs e) => InvalidateMeasure();   // another width of numbers

    private FormattedText Format(string text) => new(
        text,
        CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight,
        new Typeface(TextView?.GetValue(TextBlock.FontFamilyProperty) ?? FontFamily.Default),
        TextView?.GetValue(TextBlock.FontSizeProperty) ?? 13,
        Foreground ?? Brushes.Gray);
}
