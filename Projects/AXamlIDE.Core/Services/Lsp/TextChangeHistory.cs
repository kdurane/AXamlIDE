using System;
using System.Collections.Generic;
using System.Linq;

namespace AXamlIDE.Services.Lsp;

/// <summary>
/// The edits made to one document since each version the server was sent, so a result the server worked out for an
/// older version (diagnostics that come back after more typing) can be moved onto today's text instead of thrown away.
/// It's Visual Studio's tracking spans in miniature, kept in LSP positions (line, UTF-16 column), which is what both
/// the edits (<see cref="ContentChange"/>, in the order they happened, each against the text before it) and the
/// server's results use.
///
/// A range an edit touched (overlapping it, or typed at its very edge) can't be mapped: whatever the server said
/// about that text may no longer be true, so it's dropped until the server's next answer.
/// </summary>
public sealed class TextChangeHistory
{
    /// <summary>How many sent versions are kept; a result older than that is simply dropped, as before.</summary>
    public const int MaxVersions = 64;

    // Edits sent as version N (made after version N-1), oldest first; then the edits not sent yet.
    private readonly Queue<(int Version, ContentChange[] Changes)> _sent = new();
    private readonly List<ContentChange> _pending = [];

    /// <summary>The version the newest edits were sent as (didOpen is version 1).</summary>
    public int Version { get; private set; } = 1;

    /// <summary>An edit just made (not sent yet).</summary>
    public void Add(ContentChange change) => _pending.Add(change);

    /// <summary>The edits made so far were sent as <paramref name="version"/>.</summary>
    public void Sent(int version)
    {
        _sent.Enqueue((version, [.. _pending]));
        _pending.Clear();
        Version = version;
        while (_sent.Count > MaxVersions)
            _sent.Dequeue();
    }

    /// <summary>
    /// Every edit made since <paramref name="version"/>, sent or not, in order; null when that version is too old
    /// (or newer than anything sent).
    /// </summary>
    public IReadOnlyList<ContentChange>? ChangesSince(int version)
    {
        if (version == Version)
            return _pending;
        if (version > Version || _sent.Count == 0 || _sent.Peek().Version > version + 1)
            return null;
        return [.. _sent.Where(batch => batch.Version > version).SelectMany(batch => batch.Changes), .. _pending];
    }

    /// <summary>
    /// The range (worked out on the text of an earlier version) moved through <paramref name="changes"/>; null when
    /// one of them touched it.
    /// </summary>
    public static (int StartLine, int StartChar, int EndLine, int EndChar)? Map(
        (int StartLine, int StartChar, int EndLine, int EndChar) range, IReadOnlyList<ContentChange> changes)
    {
        var (startLine, startChar, endLine, endChar) = range;
        foreach (var change in changes)
        {
            // Entirely before the range (ending at or before its start, but not at it: typing at its edge counts).
            if (Compare(change.EndLine, change.EndChar, startLine, startChar) < 0)
            {
                (startLine, startChar) = Shift(change, startLine, startChar);
                (endLine, endChar) = Shift(change, endLine, endChar);
            }
            // Entirely after it: nothing moves.
            else if (Compare(change.StartLine, change.StartChar, endLine, endChar) > 0)
            {
            }
            else
                return null;
        }
        return (startLine, startChar, endLine, endChar);
    }

    /// <summary>A position at or after the change's end, after the change.</summary>
    private static (int Line, int Char) Shift(ContentChange change, int line, int character)
    {
        var insertedLines = 0;
        var lastLineStart = 0;
        for (var i = 0; i < change.Text.Length; i++)
        {
            if (change.Text[i] == '\r' && i + 1 < change.Text.Length && change.Text[i + 1] == '\n')
                i++;
            else if (change.Text[i] is not ('\n' or '\r'))
                continue;
            insertedLines++;
            lastLineStart = i + 1;
        }
        var newEndLine = change.StartLine + insertedLines;
        var newEndChar = insertedLines == 0 ? change.StartChar + change.Text.Length : change.Text.Length - lastLineStart;

        return line == change.EndLine
            ? (newEndLine, newEndChar + (character - change.EndChar))
            : (line - (change.EndLine - change.StartLine) + insertedLines, character);
    }

    private static int Compare(int lineA, int charA, int lineB, int charB)
        => lineA != lineB ? lineA.CompareTo(lineB) : charA.CompareTo(charB);
}
