using System;

namespace AXamlIDE.Services.Indentation;

/// <summary>What indentation a file already uses: tabs or spaces, and with spaces how many per level.</summary>
public sealed record DetectedIndent(bool UsesTabs, int? SpaceSize);

public static class IndentDetection
{
    /// <summary>True when more indented lines start with a tab than with a space. A file with no indentation yet counts as spaces.</summary>
    public static bool UsesTabs(string text) => Detect(text)?.UsesTabs ?? false;

    /// <summary>
    /// The file's indentation, or null when no line is indented yet. Tabs when more indented lines start with a tab
    /// than a space. The space size, as VS Code finds it: the step between one line's indentation and the next's
    /// that comes up most (2, 4...), the smaller one on a tie; null when no line steps in by 1-8 spaces.
    /// </summary>
    public static DetectedIndent? Detect(string text)
    {
        int tabs = 0, spaces = 0;
        Span<int> steps = stackalloc int[9];
        var previousSpaces = 0;
        var lineStart = 0;
        while (lineStart <= text.Length)
        {
            var lineEnd = text.IndexOf('\n', lineStart);
            if (lineEnd < 0)
                lineEnd = text.Length;

            var i = lineStart;
            while (i < lineEnd && text[i] == ' ')
                i++;
            var leadingSpaces = i - lineStart;
            var startsWithTab = i == lineStart && i < lineEnd && text[i] == '\t';
            var blank = i == lineEnd || (i == lineEnd - 1 && text[i] == '\r') || startsWithTab && text.AsSpan(i, lineEnd - i).IsWhiteSpace();

            if (!blank)
            {
                if (startsWithTab)
                    tabs++;
                else if (leadingSpaces > 0)
                {
                    spaces++;
                    // A doc comment's " * " lines step in by one: don't let them count.
                    var step = leadingSpaces - previousSpaces;
                    if (step is >= 1 and <= 8 && !(step == 1 && i < lineEnd && text[i] == '*'))
                        steps[step]++;
                }
                previousSpaces = startsWithTab ? 0 : leadingSpaces;
            }
            lineStart = lineEnd + 1;
        }

        if (tabs == 0 && spaces == 0)
            return null;
        if (tabs > spaces)
            return new DetectedIndent(true, null);

        int? best = null;
        for (var step = 1; step < steps.Length; step++)
        {
            if (steps[step] > 0 && (best is null || steps[step] > steps[best.Value]))
                best = step;
        }
        return new DetectedIndent(false, best);
    }
}
