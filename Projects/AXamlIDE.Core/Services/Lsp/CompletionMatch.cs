using System;
using System.Collections.Generic;

namespace AXamlIDE.Services.Lsp;

/// <summary>
/// Which letters of a completion item to highlight for what was typed, as Visual Studio shows them (bold, coloured).
/// The same tiers AvaloniaEdit's list filters by: the start of the name, then anywhere in it, then the starts of its
/// words ("oPC" in OnPropertyChanged). Case is ignored.
/// </summary>
public static class CompletionMatch
{
    /// <summary>The highlighted spans (start, length) in <paramref name="label"/>, in order; none when nothing matches.</summary>
    public static IReadOnlyList<(int Start, int Length)> Spans(string label, string query)
    {
        if (query.Length == 0 || label.Length == 0)
            return [];
        if (label.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            return [(0, query.Length)];
        var at = label.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (at >= 0)
            return [(at, query.Length)];
        return WordStarts(label, query);
    }

    /// <summary>Each typed letter against the next word start (the first letter, a capital, a letter after _ or .).</summary>
    private static IReadOnlyList<(int Start, int Length)> WordStarts(string label, string query)
    {
        var spans = new List<(int Start, int Length)>();
        var next = 0;
        for (var i = 0; i < label.Length && next < query.Length; i++)
        {
            var isWordStart = i == 0 || char.IsUpper(label[i]) || label[i - 1] is '_' or '.';
            if (!isWordStart || char.ToUpperInvariant(label[i]) != char.ToUpperInvariant(query[next]))
                continue;
            if (spans.Count > 0 && spans[^1].Start + spans[^1].Length == i)
                spans[^1] = (spans[^1].Start, spans[^1].Length + 1);   // "IO" in IOException: one span
            else
                spans.Add((i, 1));
            next++;
        }
        return next == query.Length ? spans : [];
    }
}
