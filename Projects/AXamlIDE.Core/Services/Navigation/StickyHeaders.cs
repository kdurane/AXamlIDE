using System;
using System.Collections.Generic;
using System.Linq;

namespace AXamlIDE.Services.Navigation;

/// <summary>A block of code by lines: where its header is (the line that names it) and its last line.</summary>
public readonly record struct StickyRange(int HeaderLine, int EndLine);

/// <summary>
/// Sticky scroll: which block headers stay pinned at the top of the editor. Blocks are the editor's folding regions
/// (C# braces, #region, AXAML elements). A block's header sticks while its first line has scrolled up under the
/// pinned lines and its last line is still below them; blocks inside it stack under it, up to a limit.
/// </summary>
public static class StickyHeaders
{
    /// <summary>
    /// The blocks as <see cref="ComputeSorted"/> wants them: only those over more than one
    /// line, by header line, outer before inner. Do it once per change of the blocks, not per scroll.
    /// </summary>
    public static List<StickyRange> Sort(IEnumerable<StickyRange> ranges)
        => [.. ranges.Where(range => range.EndLine > range.HeaderLine)
            .OrderBy(range => range.HeaderLine).ThenByDescending(range => range.EndLine)];

    /// <summary>
    /// The header lines to pin, outermost first, when <paramref name="topLine"/> is the first line in view
    /// (1-based lines).
    /// </summary>
    public static IReadOnlyList<int> Compute(IEnumerable<StickyRange> ranges, int topLine, int maxLines)
        => ComputeSorted(Sort(ranges), topLine, maxLines);

    /// <summary><see cref="Compute"/> on blocks already <see cref="Sort"/>ed.</summary>
    public static IReadOnlyList<int> ComputeSorted(IReadOnlyList<StickyRange> blocks, int topLine, int maxLines)
    {
        var pinned = new List<StickyRange>();
        while (pinned.Count < maxLines)
        {
            var probe = topLine + pinned.Count;   // the first line still showing under the pinned ones
            StickyRange? next = null;
            foreach (var block in blocks)
            {
                if (block.HeaderLine >= probe)
                    break;
                if (block.EndLine <= probe)
                    continue;
                if (pinned.Count > 0 && (block.HeaderLine <= pinned[^1].HeaderLine || block.EndLine > pinned[^1].EndLine))
                    continue;   // not inside the last pinned block
                next = block;
                break;
            }
            if (next is not { } found)
                break;
            pinned.Add(found);
        }
        return [.. pinned.Select(range => range.HeaderLine)];
    }

    /// <summary>
    /// The line that names a block starting on <paramref name="startLine"/>: that line, unless it's only the opening
    /// brace (braces on their own line), then the nearest line above with text.
    /// </summary>
    public static int HeaderLine(Func<int, string> lineText, int startLine)
    {
        if (!lineText(startLine).TrimStart().StartsWith('{'))
            return startLine;
        for (var line = startLine - 1; line >= 1; line--)
            if (lineText(line).Trim().Length > 0)
                return line;
        return startLine;
    }
}
