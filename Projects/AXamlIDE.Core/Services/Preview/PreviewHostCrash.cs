using System;
using System.Collections.Generic;
using System.Linq;

namespace AXamlIDE.Services.Preview;

/// <summary>
/// What to say when the preview host process dies. A crash prints ".NET Unhandled exception. Type: message" and
/// then a long stack trace, so the last few lines of output are all stack frames: the exception itself has to be
/// picked out of the output.
/// </summary>
public static class PreviewHostCrash
{
    /// <summary>How many lines of the host's output to keep (a crash's stack trace fits easily).</summary>
    public const int KeptLines = 200;

    private const int FramesShown = 4;
    private const int TailShown = 8;

    /// <summary>
    /// The message for the Problems tab: the exit code, then the unhandled exception (with any inner exceptions)
    /// and the first frames of its stack; or, when the output has no exception, its last lines.
    /// </summary>
    public static string Describe(int exitCode, IReadOnlyList<string> output)
    {
        var heading = exitCode == 134
            ? "The preview host crashed (exit code 134, an unhandled exception)."
            : $"The preview host exited with code {exitCode}.";
        var start = LastIndex(output, line => line.TrimStart().StartsWith("Unhandled exception", StringComparison.OrdinalIgnoreCase));
        var details = start < 0 ? output.TakeLast(TailShown) : Exception(output.Skip(start));
        var text = string.Join(Environment.NewLine, details);
        return text.Length == 0 ? heading : heading + Environment.NewLine + text;
    }

    /// <summary>The exception's message lines (inner exceptions included) and the first few frames of the stack.</summary>
    private static IEnumerable<string> Exception(IEnumerable<string> lines)
    {
        var frames = 0;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("at ", StringComparison.Ordinal))
            {
                if (frames++ < FramesShown)
                    yield return line;
                else if (frames == FramesShown + 1)
                    yield return "   ...";
            }
            else if (!trimmed.StartsWith("--- End of", StringComparison.Ordinal))
                yield return line;
        }
    }

    private static int LastIndex(IReadOnlyList<string> lines, Func<string, bool> match)
    {
        for (var i = lines.Count - 1; i >= 0; i--)
            if (match(lines[i]))
                return i;
        return -1;
    }
}
