using System;
using System.Globalization;

namespace AXamlIDE.Services.Typing;

/// <summary>
/// One change to the text and where the selection goes afterwards: replace <see cref="Length"/> characters at
/// <see cref="Offset"/> with <see cref="Text"/>, then select from <see cref="Anchor"/> to <see cref="Caret"/>
/// (the same offset for a plain caret). Offsets after the change.
/// </summary>
public sealed record LineEdit(int Offset, int Length, string Text, int Anchor, int Caret);

/// <summary>
/// The editor's line commands: move lines up/down, duplicate, delete, join, upper/lower case. Each works on
/// the lines the selection touches (a selection ending at the start of a line leaves that line out), or the
/// caret's line, and returns one edit, or null when there's nothing to do (moving the first line up).
/// Line breaks stay as the file has them (\r\n, \n or \r).
/// </summary>
public static class LineEdits
{
    /// <summary>Swap the selected lines with the line above. The selection moves with them.</summary>
    public static LineEdit? MoveUp(string text, int anchor, int caret)
    {
        var block = Block.Of(text, anchor, caret);
        if (block.Start == 0)
            return null;
        var above = LineAt(text, BreakStartBefore(text, block.Start));
        var lines = text[block.Start..block.End];
        var aboveText = text[above.Start..above.End];
        var aboveBreak = text[above.End..block.Start];
        var shift = -(aboveText.Length + aboveBreak.Length);
        return new LineEdit(above.Start, block.End - above.Start, lines + aboveBreak + aboveText, anchor + shift, caret + shift);
    }

    /// <summary>Swap the selected lines with the line below. The selection moves with them.</summary>
    public static LineEdit? MoveDown(string text, int anchor, int caret)
    {
        var block = Block.Of(text, anchor, caret);
        if (block.End == text.Length)
            return null;
        var belowStart = block.End + BreakLength(text, block.End);
        var below = LineAt(text, belowStart);
        var lines = text[block.Start..block.End];
        var lineBreak = text[block.End..belowStart];
        var belowText = text[below.Start..below.End];
        var shift = belowText.Length + lineBreak.Length;
        var end = below.End;   // a selection that took in the break after the lines can't go past the new last line
        return new LineEdit(block.Start, below.End - block.Start, belowText + lineBreak + lines,
            Math.Min(anchor + shift, end), Math.Min(caret + shift, end));
    }

    /// <summary>
    /// A selection inside one line: a copy of it straight after, selected. Otherwise a copy of the lines below
    /// them, with the caret (and selection) on the copy.
    /// </summary>
    public static LineEdit Duplicate(string text, int anchor, int caret)
    {
        var (start, end) = Ordered(anchor, caret);
        if (start != end && LineAt(text, start).Start == LineAt(text, end).Start)
        {
            var copy = text[start..end];
            return new LineEdit(end, 0, copy, anchor + copy.Length, caret + copy.Length);
        }

        var block = Block.Of(text, anchor, caret);
        var lineBreak = NewLine(text, block.End);
        var lines = text[block.Start..block.End];
        var shift = lines.Length + lineBreak.Length;
        return new LineEdit(block.End, 0, lineBreak + lines, anchor + shift, caret + shift);
    }

    /// <summary>Remove the selected lines. The caret stays in its column on the line that takes their place.</summary>
    public static LineEdit Delete(string text, int anchor, int caret)
    {
        var block = Block.Of(text, anchor, caret);
        var column = caret - LineAt(text, caret).Start;
        int removeStart = block.Start, removeEnd = block.End;
        if (block.End < text.Length)
            removeEnd += BreakLength(text, block.End);                   // the lines and the break after them
        else if (block.Start > 0)
            removeStart = BreakStartBefore(text, block.Start);             // the last line: the break before it

        var after = text[..removeStart] + text[removeEnd..];
        var line = LineAt(after, Math.Min(block.Start, after.Length));
        var newCaret = line.Start + Math.Min(column, line.End - line.Start);
        return new LineEdit(removeStart, removeEnd - removeStart, "", newCaret, newCaret);
    }

    /// <summary>
    /// Join the selected lines into one (or the caret's line with the next): each break and the indent after it
    /// become one space (none after an empty line or before an empty line).
    /// </summary>
    public static LineEdit? Join(string text, int anchor, int caret)
    {
        var block = Block.Of(text, anchor, caret);
        var end = block.End;
        if (LineAt(text, block.Start).End == block.End)   // one line: take in the next
        {
            if (block.End == text.Length)
                return null;
            end = LineAt(text, block.End + BreakLength(text, block.End)).End;
        }

        var joined = new System.Text.StringBuilder();
        var position = block.Start;
        int caretInResult = -1;
        while (true)
        {
            var line = LineAt(text, position);
            var part = text[line.Start..line.End];
            if (position != block.Start)
            {
                part = part.TrimStart(' ', '\t');
                var trimmed = joined.ToString().TrimEnd(' ', '\t');
                joined.Length = trimmed.Length;
                if (caretInResult < 0)
                    caretInResult = joined.Length;   // the first join point, before the space
                if (trimmed.Length > 0 && part.Length > 0)
                    joined.Append(' ');
            }
            joined.Append(part);
            if (line.End >= end)
                break;
            position = line.End + BreakLength(text, line.End);
        }

        var result = joined.ToString();
        var (selStart, selEnd) = Ordered(anchor, caret);
        if (selStart != selEnd && LineAt(text, selStart).Start != LineAt(text, selEnd).Start)
            return new LineEdit(block.Start, end - block.Start, result, block.Start, block.Start + result.Length);
        var newCaret = block.Start + caretInResult;
        return new LineEdit(block.Start, end - block.Start, result, newCaret, newCaret);
    }

    /// <summary>Upper-case the selection, or the word at the caret. The selection stays.</summary>
    public static LineEdit? ToUpper(string text, int anchor, int caret) => ChangeCase(text, anchor, caret, upper: true);

    /// <summary>Lower-case the selection, or the word at the caret. The selection stays.</summary>
    public static LineEdit? ToLower(string text, int anchor, int caret) => ChangeCase(text, anchor, caret, upper: false);

    private static LineEdit? ChangeCase(string text, int anchor, int caret, bool upper)
    {
        var (start, end) = Ordered(anchor, caret);
        if (start == end)
        {
            while (start > 0 && IsWordChar(text[start - 1])) start--;
            while (end < text.Length && IsWordChar(text[end])) end++;
            if (start == end)
                return null;
        }
        var original = text[start..end];
        var changed = upper ? original.ToUpper(CultureInfo.CurrentCulture) : original.ToLower(CultureInfo.CurrentCulture);
        if (changed == original || changed.Length != original.Length)   // a length change (German ß) would shift the selection
            return null;
        return new LineEdit(start, end - start, changed, anchor, caret);
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static (int Start, int End) Ordered(int a, int b) => a <= b ? (a, b) : (b, a);

    /// <summary>The lines the selection touches: from the first one's start to the last one's end (before its break).</summary>
    private readonly record struct Block(int Start, int End)
    {
        public static Block Of(string text, int anchor, int caret)
        {
            var (start, end) = Ordered(anchor, caret);
            var first = LineAt(text, start);
            var last = LineAt(text, end);
            if (end > start && end == last.Start && last.Start > first.Start)   // ends at a line's start: not that line
                last = LineAt(text, BreakStartBefore(text, end));
            return new Block(first.Start, last.End);
        }
    }

    /// <summary>The line holding <paramref name="offset"/>: its start and its end before the break.</summary>
    private static (int Start, int End) LineAt(string text, int offset)
    {
        var start = offset;
        while (start > 0 && text[start - 1] is not ('\n' or '\r'))
            start--;
        var end = offset;
        while (end < text.Length && text[end] is not ('\n' or '\r'))
            end++;
        return (start, end);
    }

    /// <summary>Where the break ending just before <paramref name="lineStart"/> (a line's start, not the first) begins.</summary>
    private static int BreakStartBefore(string text, int lineStart)
        => lineStart >= 2 && text[lineStart - 2] == '\r' && text[lineStart - 1] == '\n' ? lineStart - 2 : lineStart - 1;

    /// <summary>How long the line break at <paramref name="offset"/> is: 2 for \r\n, 1 for \n or \r, 0 at the end.</summary>
    private static int BreakLength(string text, int offset)
        => offset >= text.Length ? 0
            : text[offset] == '\r' && offset + 1 < text.Length && text[offset + 1] == '\n' ? 2
            : 1;

    /// <summary>The break after the line ending at <paramref name="lineEnd"/>, or the file's first one at its end.</summary>
    private static string NewLine(string text, int lineEnd)
    {
        if (lineEnd < text.Length)
            return text.Substring(lineEnd, BreakLength(text, lineEnd));
        var first = text.IndexOfAny(['\r', '\n']);
        return first < 0 ? "\n" : text.Substring(first, BreakLength(text, first));
    }
}
