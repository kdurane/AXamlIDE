using System;
using System.Collections.Generic;

namespace AXamlIDE.Services.CSharp;

/// <summary>What kind of string literal a position in C# is inside, for splitting it on Enter.</summary>
public enum SplittableString
{
    /// <summary>Not in a string that can be split: code, a comment, a verbatim or raw string, a character literal,
    /// the middle of an escape ("\n"), or a string inside an interpolation hole.</summary>
    None,

    /// <summary>The text of a regular string: <c>"abc"</c>.</summary>
    Regular,

    /// <summary>The text (not a hole) of an interpolated string: <c>$"abc {x}"</c>.</summary>
    Interpolated
}

/// <summary>
/// "Split string literal": Enter inside <c>"abc|def"</c> gives <c>"abc" +</c> and <c>"def"</c> on the next
/// line. This finds whether a position is in such a string, reading the C# text from the start (comments, character
/// literals, verbatim and raw strings, interpolation holes and preprocessor lines are skipped properly, so a quote in
/// one of them doesn't confuse it). Roslyn's language server doesn't offer this: elsewhere it's an editor
/// command, not LSP.
/// </summary>
public static class CSharpStringSplit
{
    private sealed class Frame
    {
        public bool IsString;
        public bool Interpolated;
        public bool Verbatim;
        public int BraceDepth;   // code frames: '{' nesting inside an interpolation hole
    }

    /// <summary>The string <paramref name="offset"/> (a caret position: between two characters) can split.</summary>
    public static SplittableString KindAt(string text, int offset) => KindAt(text.AsSpan(), offset);

    /// <summary><see cref="KindAt(string, int)"/> over a span (the editor's pooled copy of the text before the caret).</summary>
    public static SplittableString KindAt(ReadOnlySpan<char> text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var frames = new Stack<Frame>();
        frames.Push(new Frame());   // the file's own code
        var lineStart = true;        // only whitespace since the last line break (for #preprocessor lines)
        var i = 0;
        while (i < offset)
        {
            var top = frames.Peek();
            var c = text[i];
            var next = At(text, i + 1);

            if (top.IsString)
            {
                if (c == '\n')
                {
                    if (!top.Verbatim)
                        frames.Pop();   // an unterminated regular string ends with its line
                    i++;
                    lineStart = true;
                }
                else if (!top.Verbatim && c == '\\')
                    i += 2;
                else if (c == '"' && top.Verbatim && next == '"')
                    i += 2;
                else if (c == '"')
                {
                    frames.Pop();
                    i++;
                }
                else if (top.Interpolated && c == '{' && next == '{')
                    i += 2;
                else if (top.Interpolated && c == '{')
                {
                    frames.Push(new Frame());
                    i++;
                }
                else
                    i++;
                continue;
            }

            // In code (the file's own, or an interpolation hole's).
            if (c == '\n')
            {
                lineStart = true;
                i++;
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            var wasLineStart = lineStart;
            lineStart = false;

            if (c == '#' && wasLineStart && frames.Count == 1)
                i = LineEnd(text, i);
            else if (c == '/' && next == '/')
                i = LineEnd(text, i);
            else if (c == '/' && next == '*')
            {
                var end = IndexOf(text, "*/", i + 2);
                i = end < 0 ? text.Length : end + 2;
            }
            else if (c == '\'')
                i = CharLiteralEnd(text, i);
            else if (StringStart(text, i) is var (quoteAt, dollars, verbatim) && quoteAt >= 0)
            {
                var quotes = CountQuotes(text, quoteAt);
                if (quotes >= 3)
                    i = RawEnd(text, quoteAt, quotes);
                else
                {
                    frames.Push(new Frame { IsString = true, Interpolated = dollars > 0, Verbatim = verbatim });
                    i = quoteAt + 1;
                }
            }
            else if (c == '{')
            {
                top.BraceDepth++;
                i++;
            }
            else if (c == '}')
            {
                if (top.BraceDepth == 0 && frames.Count > 1)
                    frames.Pop();   // the hole closes: back in its string
                else
                    top.BraceDepth = Math.Max(0, top.BraceDepth - 1);
                i++;
            }
            else
                i++;
        }

        if (i > offset)
            return SplittableString.None;   // the position is inside something skipped whole (an escape, a comment...)
        var at = frames.Peek();
        if (!at.IsString || at.Verbatim || frames.Count > 2)
            return SplittableString.None;   // code, a verbatim string, or a string inside a hole
        return at.Interpolated ? SplittableString.Interpolated : SplittableString.Regular;
    }

    private static char At(ReadOnlySpan<char> text, int index) => index < text.Length ? text[index] : '\0';

    private static int LineEnd(ReadOnlySpan<char> text, int from)
    {
        var end = IndexOf(text, '\n', from);
        return end < 0 ? text.Length : end;
    }

    /// <summary>Where a string's opening quote is, after its $ and @ prefix; -1 when <paramref name="i"/> doesn't start one.</summary>
    private static (int QuoteAt, int Dollars, bool Verbatim) StringStart(ReadOnlySpan<char> text, int i)
    {
        var j = i;
        var dollars = 0;
        var verbatim = false;
        while (j < text.Length && (text[j] == '$' || text[j] == '@'))
        {
            if (text[j] == '$')
                dollars++;
            else if (verbatim)
                return (-1, 0, false);
            else
                verbatim = true;
            j++;
        }
        return At(text, j) == '"' ? (j, dollars, verbatim) : (-1, 0, false);
    }

    private static int CountQuotes(ReadOnlySpan<char> text, int from)
    {
        var count = 0;
        while (from + count < text.Length && text[from + count] == '"')
            count++;
        return count;
    }

    /// <summary>Just past a raw string's closing quotes (as many as opened it), or the end of the text.</summary>
    private static int RawEnd(ReadOnlySpan<char> text, int quoteAt, int quotes)
    {
        var i = quoteAt + quotes;
        while (i < text.Length)
        {
            if (text[i] == '"')
            {
                var run = CountQuotes(text, i);
                if (run >= quotes)
                    return i + run;
                i += run;
            }
            else
                i++;
        }
        return text.Length;
    }

    private static int CharLiteralEnd(ReadOnlySpan<char> text, int i)
    {
        i++;
        while (i < text.Length && text[i] != '\'' && text[i] != '\n')
            i += text[i] == '\\' ? 2 : 1;
        return Math.Min(text.Length, i + 1);
    }

    // string.IndexOf(value, startIndex) for a span: the index in the whole text, or -1.
    private static int IndexOf(ReadOnlySpan<char> text, char value, int start)
    {
        if (start >= text.Length)
            return -1;
        var found = text[start..].IndexOf(value);
        return found < 0 ? -1 : start + found;
    }

    private static int IndexOf(ReadOnlySpan<char> text, string value, int start)
    {
        if (start >= text.Length)
            return -1;
        var found = text[start..].IndexOf(value.AsSpan(), StringComparison.Ordinal);
        return found < 0 ? -1 : start + found;
    }
}
