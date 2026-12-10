using System;
using System.Collections.Generic;

namespace AXamlIDE.Services.Git;

/// <summary>
/// One side of a <see cref="SideBySideDiff"/> laid over that side's own text, which has no filler lines in it (so
/// it can be edited, and copied, as the file it is). Each document line gets what it is in the diff, and how many
/// rows of space to leave above it: the filler rows opposite the other side's added or removed lines. Rows count
/// both: a side's lines and spaces add up to the same <see cref="RowCount"/> as the other side's
/// (<see cref="PaddedTo"/>), which is what keeps them lined up.
/// </summary>
public sealed class DiffSideLayout
{
    private readonly DiffLine?[] _lines;   // per document line (0-based); null: past what the diff covers (unchanged)
    private readonly int[] _spaceAbove;    // per document line, in rows
    private readonly int[] _rows;          // per document line: its row (0-based)

    private DiffSideLayout(DiffLine?[] lines, int[] spaceAbove, int spaceAtEnd)
    {
        _lines = lines;
        _spaceAbove = spaceAbove;
        SpaceAtEnd = spaceAtEnd;
        _rows = new int[lines.Length];
        var row = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            row += spaceAbove[i];
            _rows[i] = row++;
        }
        RowCount = row + spaceAtEnd;
    }

    /// <summary>The document's lines.</summary>
    public int LineCount => _lines.Length;

    /// <summary>Rows of space after the last line (opposite lines the other side has at its end).</summary>
    public int SpaceAtEnd { get; }

    /// <summary>Lines and spaces together: the height of this side in lines.</summary>
    public int RowCount { get; }

    /// <summary>No spaces and nothing changed (a binary file's message, or before the diff is read).</summary>
    public static DiffSideLayout Plain(int lineCount)
        => new(new DiffLine?[Math.Max(1, lineCount)], new int[Math.Max(1, lineCount)], 0);

    /// <summary>
    /// Lay <paramref name="side"/> (one side's rows, fillers included) over a document of
    /// <paramref name="lineCount"/> lines, <paramref name="isEmpty"/> when it has no text at all.
    /// </summary>
    public static DiffSideLayout Build(IReadOnlyList<DiffLine> side, int lineCount, bool isEmpty)
    {
        lineCount = Math.Max(1, lineCount);
        var lines = new DiffLine?[lineCount];
        var spaceAbove = new int[lineCount];
        var line = 0;
        var pending = 0;
        var first = 0;

        // An empty document still has one (empty) line: let it stand for the first filler row, as the old text
        // showed it (a new file's left side, a deleted file's right side), so it doesn't add a row of its own.
        if (isEmpty && side.Count > 0 && side[0].Kind == DiffLineKind.Filler)
        {
            lines[0] = side[0];
            line = 1;
            first = 1;
        }

        for (var row = first; row < side.Count; row++)
        {
            if (side[row].Kind == DiffLineKind.Filler || line >= lineCount)
            {
                pending++;   // a filler, or a line the document doesn't have (the text changed since the diff)
                continue;
            }
            lines[line] = side[row];
            spaceAbove[line] = pending;
            pending = 0;
            line++;
        }
        return new DiffSideLayout(lines, spaceAbove, pending);
    }

    /// <summary>This layout with more space at the end, so it's <paramref name="rowCount"/> rows high.</summary>
    public DiffSideLayout PaddedTo(int rowCount)
        => rowCount <= RowCount ? this : new DiffSideLayout(_lines, _spaceAbove, SpaceAtEnd + rowCount - RowCount);

    /// <summary>What document line <paramref name="line"/> (1-based) is in the diff; null when it's past what the diff covers.</summary>
    public DiffLine? LineAt(int line) => line >= 1 && line <= _lines.Length ? _lines[line - 1] : null;

    /// <summary>Rows of space above document line <paramref name="line"/> (1-based).</summary>
    public int SpaceAbove(int line) => line >= 1 && line <= _spaceAbove.Length ? _spaceAbove[line - 1] : 0;

    /// <summary>Rows of space below document line <paramref name="line"/> (1-based): only the last line has any.</summary>
    public int SpaceBelow(int line) => line == _lines.Length ? SpaceAtEnd : 0;

    /// <summary>The row document line <paramref name="line"/> (1-based) is on (0-based).</summary>
    public int RowOf(int line) => _rows[Math.Clamp(line, 1, _rows.Length) - 1];

    /// <summary>The document line (1-based) on <paramref name="row"/>, or the first one after it (the last line past the end).</summary>
    public int LineAtRow(int row)
    {
        var index = Array.BinarySearch(_rows, row);
        if (index < 0)
            index = ~index;
        return Math.Min(index, _rows.Length - 1) + 1;
    }
}
