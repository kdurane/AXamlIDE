using System;
using System.Collections.Generic;
using System.Linq;

namespace AXamlIDE.Services.Xaml;

/// <summary>
/// What auto-closing tags needs to know about the text after the caret:
///   - typing '&gt;' adds &lt;/Grid&gt; only when the element hasn't already got one (the '&gt;' was deleted and is
///     being typed again: its content and end tag are still there);
///   - typing '/' before the '&gt;' of an empty element (&lt;Grid&gt;&lt;/Grid&gt;) makes it self-closing, so its end
///     tag goes;
///   - editing a tag's name edits the name in its pair too (the start tag's end tag, or the end tag's start tag).
/// </summary>
public static class XamlTagClosing
{
    /// <summary>
    /// Whether the element whose start tag ends just before <paramref name="from"/> is closed later in the text. The
    /// elements after it are matched up in pairs; the first end tag left over is either this one's (closed) or its
    /// parent's (not closed). When the parent has the same name (a Grid in a Grid) the two can't be told apart by
    /// nesting, so the end tag counts as this one's only if it's on the same line or lined up under it.
    /// </summary>
    public static bool HasEndTag(string text, int from, string tagName)
    {
        var tagStart = from > 0 ? text.LastIndexOf('<', from - 1) : -1;
        return tagStart >= 0
               && LeftoverEndTag(text, from) is { } end
               && end.Name == tagName
               && LinedUp(text, end.TagStart, tagStart);
    }

    /// <summary>
    /// Where the start tag whose name ends at <paramref name="nameEnd"/> already ends: the index of its '&gt;', or -1
    /// when it isn't finished (another tag or the end of the text comes first), i.e. the element is still being typed.
    /// </summary>
    public static int StartTagEnd(string text, int nameEnd) => TagEnd(text, nameEnd);

    /// <summary>
    /// The tag name (start or end tag) that the range <paramref name="from"/>..<paramref name="to"/> lies in, edges
    /// included, for editing it along with the other tag's: start and length of the whole name, and whether it's an end
    /// tag. The name may be empty ("&lt;&gt;"). Null when the range isn't inside a tag name.
    /// </summary>
    public static (int Start, int Length, bool IsEnd)? TagNameAt(string text, int from, int to)
    {
        if (from < 0 || to > text.Length || from > to)
            return null;
        for (var i = from; i < to; i++)
            if (!IsNameChar(text[i]))
                return null;
        var start = from;
        while (start > 0 && IsNameChar(text[start - 1]))
            start--;
        var end = to;
        while (end < text.Length && IsNameChar(text[end]))
            end++;
        if (start == 0 || text[start - 1] is not ('<' or '/'))
            return null;
        var isEnd = text[start - 1] == '/';
        if (isEnd && (start < 2 || text[start - 2] != '<'))
            return null;
        if (!isEnd && start == end && start < text.Length && text[start] == '/')
            return null;   // "<|/": before an end tag's '/', not an empty start tag's name
        return (start, end - start, isEnd);
    }

    /// <summary>
    /// The name in the tag that pairs with the tag name at <paramref name="nameStart"/>: a start tag's end tag, or an end
    /// tag's start tag. It must have the same name, and be on the same line or lined up with it (a Grid left unclosed
    /// in a Grid mustn't take its parent's end tag). Null when there's none: a self-closing or unfinished start tag, or
    /// tags that don't match up.
    /// </summary>
    public static (int Start, int Length)? PairedTagName(string text, int nameStart, int nameLength, bool isEnd)
    {
        var name = text.Substring(nameStart, nameLength);
        if (!isEnd)
        {
            var tagStart = nameStart - 1;
            var gt = TagEnd(text, nameStart + nameLength);
            if (gt < 0 || text[gt - 1] == '/')
                return null;
            return LeftoverEndTag(text, gt + 1) is { } end && end.Name == name && LinedUp(text, end.TagStart, tagStart)
                ? (end.TagStart + 2, name.Length)
                : null;
        }

        // An end tag: match up the tags before it; the innermost one still open is its start tag.
        var endTagStart = nameStart - 2;
        var open = new Stack<(string Name, int TagStart)>();
        foreach (var (TagStart, Name, IsEnd, SelfClosing) in Tags(text, 0))
        {
            if (TagStart >= endTagStart)
                break;
            if (IsEnd)
            {
                if (open.Any(t => t.Name == Name))
                    while (open.Pop().Name != Name) { }
            }
            else if (!SelfClosing)
                open.Push((Name, TagStart));
        }
        return open.TryPeek(out var start) && start.Name == name && LinedUp(text, endTagStart, start.TagStart)
            ? (start.TagStart + 1, name.Length)
            : null;
    }

    /// <summary>
    /// Matches up the elements from <paramref name="from"/> on in pairs and returns the first end tag left over: the
    /// one closing the element open at <paramref name="from"/>, or one of its parents'.
    /// </summary>
    private static (int TagStart, string Name)? LeftoverEndTag(string text, int from)
    {
        var open = new Stack<string>();
        foreach (var (TagStart, Name, IsEnd, SelfClosing) in Tags(text, from))
        {
            if (IsEnd)
            {
                if (open.Count == 0)
                    return (TagStart, Name);
                // Pop to the matching start tag; one that never matches (a typo) is ignored.
                if (open.Contains(Name))
                    while (open.Pop() != Name) { }
            }
            else if (!SelfClosing)
            {
                open.Push(Name);
            }
        }
        return null;
    }

    /// <summary>
    /// The start and end tags from <paramref name="from"/> on, skipping comments, CDATA and processing instructions.
    /// An unfinished start tag counts as open (not self-closing).
    /// </summary>
    private static IEnumerable<(int TagStart, string Name, bool IsEnd, bool SelfClosing)> Tags(string text, int from)
    {
        var i = from;
        while ((i = text.IndexOf('<', i)) >= 0)
        {
            if (Skip(text, i, "<!--", "-->") is { } afterComment) { i = afterComment; continue; }
            if (Skip(text, i, "<![CDATA[", "]]>") is { } afterData) { i = afterData; continue; }
            if (Skip(text, i, "<?", "?>") is { } afterInstruction) { i = afterInstruction; continue; }

            var isEnd = i + 1 < text.Length && text[i + 1] == '/';
            var nameStart = isEnd ? i + 2 : i + 1;
            var nameEnd = nameStart;
            while (nameEnd < text.Length && IsNameChar(text[nameEnd]))
                nameEnd++;
            if (nameEnd == nameStart)
            {
                i++;   // a stray '<'
                continue;
            }
            var tagEnd = TagEnd(text, nameEnd);
            yield return (i, text[nameStart..nameEnd], isEnd, !isEnd && tagEnd >= 0 && text[tagEnd - 1] == '/');
            i = tagEnd < 0 ? nameEnd : tagEnd + 1;   // unfinished: carry on from the next tag
        }
    }

    /// <summary>An end tag on the same line as the start tag, or with the same indent.</summary>
    private static bool LinedUp(string text, int endTagStart, int tagStart)
        => LineStart(text, endTagStart) == LineStart(text, tagStart) || Indent(text, endTagStart) == Indent(text, tagStart);

    /// <summary>
    /// With the start tag's '&gt;' at <paramref name="gt"/>: the range from just after it to the end of an end tag for
    /// <paramref name="tagName"/> that follows with nothing but whitespace between, or null when the element isn't empty.
    /// </summary>
    public static (int Start, int Length)? EmptyEndTagAfter(string text, int gt, string tagName)
    {
        if (gt >= text.Length || text[gt] != '>')
            return null;
        var i = gt + 1;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
            i++;
        var endTag = $"</{tagName}";
        if (string.CompareOrdinal(text, i, endTag, 0, endTag.Length) != 0)
            return null;
        i += endTag.Length;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
            i++;
        return i < text.Length && text[i] == '>' ? (gt + 1, i + 1 - (gt + 1)) : null;
    }

    /// <summary>
    /// Where the tag whose name ends at <paramref name="from"/> ends ('&gt;' outside quotes), or -1 when another tag
    /// starts first (this one is unfinished) or the text ends.
    /// </summary>
    private static int TagEnd(string text, int from)
    {
        char? quote = null;
        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is { } q)
            {
                if (c == q)
                    quote = null;
            }
            else if (c is '"' or '\'')
                quote = c;
            else if (c == '>')
                return i;
            else if (c == '<')
                return -1;   // a tag left unfinished: stop here rather than misread the rest
        }
        return -1;
    }

    private static int LineStart(string text, int at) => at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

    /// <summary>The width of the whitespace that starts the line holding <paramref name="at"/>.</summary>
    private static string Indent(string text, int at)
    {
        var start = LineStart(text, at);
        var end = start;
        while (end < text.Length && text[end] is ' ' or '\t')
            end++;
        return text[start..end];
    }

    private static int? Skip(string text, int at, string start, string end)
    {
        if (string.CompareOrdinal(text, at, start, 0, start.Length) != 0)
            return null;
        var close = text.IndexOf(end, at + start.Length, StringComparison.Ordinal);
        return close < 0 ? text.Length : close + end.Length;
    }

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or ':' or '.' or '-';
}
