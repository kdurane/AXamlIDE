using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AXamlIDE.Services.Preview;

/// <summary>A change to a text: <see cref="Length"/> characters at <see cref="Offset"/> replaced by <see cref="Text"/>.</summary>
public sealed record TextEdit(int Offset, int Length, string Text)
{
    /// <summary>The text with the edits made (they must not overlap).</summary>
    public static string Apply(string text, IReadOnlyList<TextEdit> edits)
    {
        if (edits.Count == 0)
            return text;
        var result = new StringBuilder(text.Length + edits.Sum(edit => edit.Text.Length));
        var at = 0;
        foreach (var edit in edits.OrderBy(edit => edit.Offset))
        {
            result.Append(text, at, edit.Offset - at).Append(edit.Text);
            at = edit.Offset + edit.Length;
        }
        return result.Append(text, at, text.Length - at).ToString();
    }
}

/// <summary>
/// The XAML a preview was given, and how its places match the document's: the preview may be sent the document with
/// a few edits (the theme wrapper), and Avalonia tells where a control came from as a line and column of that text.
/// Elements are those of the document's own text (<see cref="Original"/>).
/// </summary>
public sealed class PreviewSource
{
    private readonly IReadOnlyList<TextEdit> _edits;
    private readonly LineStarts _sentLines;

    public PreviewSource(string original, IReadOnlyList<TextEdit> edits)
    {
        Original = original;
        _edits = [.. edits.OrderBy(edit => edit.Offset)];
        Text = TextEdit.Apply(original, _edits);
        _sentLines = new LineStarts(Text);
        Elements = XamlElementSpans.Read(original) ?? [];
    }

    /// <summary>The document as the preview is sent it: in the chosen theme, and an icon dictionary with its gallery.</summary>
    public static PreviewSource For(string original, string theme)
        => new(original, [.. PreviewThemeVariant.Edits(original, theme), .. PreviewResourceGallery.Edits(original, theme)]);

    /// <summary>The document's text when it was sent.</summary>
    public string Original { get; }

    /// <summary>What the preview was sent.</summary>
    public string Text { get; }

    public IReadOnlyList<XamlElementSpan> Elements { get; }

    /// <summary>The element a control came from, by the line and column Avalonia gives (of <see cref="Text"/>); null for none (the theme wrapper's own).</summary>
    public XamlElementSpan? ElementAt(int line, int column)
    {
        var offset = ToOriginal(_sentLines.Offset(line, column));
        return offset is { } original ? Elements.FirstOrDefault(element => element.NameStart == original) : null;
    }

    /// <summary>Where Avalonia says a control from this element came from (line and column of <see cref="Text"/>).</summary>
    public (int Line, int Column) SentPosition(XamlElementSpan element) => _sentLines.Position(ToSent(element.NameStart));

    /// <summary>The objects around an offset of <see cref="Original"/>, innermost first: the element it's in and its
    /// ancestors, without property elements (they make no control).</summary>
    public IEnumerable<XamlElementSpan> Enclosing(int offset)
    {
        for (var i = XamlElementSpans.Innermost(Elements, offset); i >= 0; i = Elements[i].Parent)
            if (!Elements[i].IsPropertyElement)
                yield return Elements[i];
    }

    private int ToSent(int offset)
    {
        var shift = 0;
        foreach (var edit in _edits)
        {
            if (edit.Offset > offset)
                break;
            if (offset < edit.Offset + edit.Length)
                return edit.Offset + shift;   // inside text the edit replaced
            shift += edit.Text.Length - edit.Length;
        }
        return offset + shift;
    }

    /// <summary>Null for a place in text an edit added.</summary>
    private int? ToOriginal(int sent)
    {
        var shift = 0;
        foreach (var edit in _edits)
        {
            var start = edit.Offset + shift;
            if (sent < start)
                break;
            if (sent < start + edit.Text.Length)
                return null;
            shift += edit.Text.Length - edit.Length;
        }
        return sent - shift;
    }
}
