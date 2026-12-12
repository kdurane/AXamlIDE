using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using AXamlIDE.Views;

namespace AXamlIDE.Editor.Highlighting;

/// <summary>
/// Draws the occurrences: of the selected word (found here, by text), or of the symbol at the caret (found by the
/// language server, <see cref="SetSymbolUses"/>), where the writes get the stronger colour, as in VS Code.
/// </summary>
public sealed class OccurrenceRenderer : IBackgroundRenderer
{
    private readonly List<TextSegment> _segments = [];
    private readonly HashSet<TextSegment> _writes = [];

    /// <summary>The occurrences found by the last <see cref="Update"/> or <see cref="SetSymbolUses"/> (the overview ruler marks them too).</summary>
    public IReadOnlyList<TextSegment> Segments => _segments;

    public KnownLayer Layer => KnownLayer.Selection;

    public void Update(TextDocument? document, string? word)
    {
        _segments.Clear();
        _writes.Clear();
        if (document is null || string.IsNullOrEmpty(word) || !IsIdentifier(word))
            return;

        var text = document.Text;
        var offset = 0;
        while ((offset = text.IndexOf(word, offset, System.StringComparison.Ordinal)) >= 0)
        {
            var end = offset + word.Length;
            if ((offset == 0 || !IsIdentifierCharacter(text[offset - 1]))
                && (end == text.Length || !IsIdentifierCharacter(text[end])))
            {
                _segments.Add(new TextSegment { StartOffset = offset, Length = word.Length });
            }

            offset = end;
        }
    }

    /// <summary>The symbol's uses, as offsets in the document now; <c>Write</c> for an assignment.</summary>
    public void SetSymbolUses(IEnumerable<(int Start, int End, bool Write)> uses)
    {
        _segments.Clear();
        _writes.Clear();
        foreach (var (start, end, write) in uses.OrderBy(use => use.Start))
        {
            var segment = new TextSegment { StartOffset = start, Length = end - start };
            _segments.Add(segment);
            if (write)
                _writes.Add(segment);
        }
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_segments.Count == 0 || !textView.VisualLinesValid || textView.VisualLines.Count == 0)
            return;

        var firstOffset = textView.VisualLines.First().FirstDocumentLine.Offset;
        var lastLine = textView.VisualLines.Last().LastDocumentLine;
        var viewLength = lastLine.EndOffset - firstOffset;

        if (ThemeBrushes.Get("WordHighlightBrush") is not { } brush)
            return;
        var strong = ThemeBrushes.Get("WordHighlightStrongBrush") ?? brush;

        foreach (var segment in _segments)
        {
            if (segment.EndOffset <= firstOffset || segment.StartOffset >= firstOffset + viewLength)
                continue;

            var fill = _writes.Contains(segment) ? strong : brush;
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                drawingContext.FillRectangle(fill, LineBands.Trim(textView, rect));
        }
    }

    private static bool IsIdentifier(string value)
    {
        if (value.Length == 0 || !IsIdentifierStart(value[0]))
            return false;

        for (var i = 1; i < value.Length; i++)
            if (!IsIdentifierCharacter(value[i]))
                return false;

        return true;
    }

    private static bool IsIdentifierStart(char value)
        => char.IsLetter(value) || value == '_';

    private static bool IsIdentifierCharacter(char value)
        => char.IsLetterOrDigit(value) || value == '_';
}
