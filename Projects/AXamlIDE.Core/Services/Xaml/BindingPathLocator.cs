using System;
using System.Collections.Generic;
using AXamlIDE.CompletionEngine.Completion;

namespace AXamlIDE.Services.Xaml;

/// <summary>
/// A binding path under the caret: in <c>ItemsSource="{Binding Run.StartupProjects}"</c> with the caret on
/// "StartupProjects", the path is "Run.StartupProjects" and the segment is 1 ("Run" is 0).
/// </summary>
/// <param name="Path">The whole path, as written.</param>
/// <param name="SegmentIndex">Which dot-separated part the caret is on.</param>
/// <param name="SegmentStart">Where that part starts in the text.</param>
/// <param name="SegmentLength">Its length.</param>
/// <param name="Source">Where the path starts when it isn't the data context, as a path start (BindingSourceSyntax):
/// "#box" for ElementName=box, "$parent[Window]" for RelativeSource AncestorType=Window, "$self"...</param>
public sealed record BindingPathAtCaret(string Path, int SegmentIndex, int SegmentStart, int SegmentLength, string? Source = null)
{
    /// <summary>
    /// The path as the engine walks it: with ElementName=box, "Text" is "#box.Text" (and the segment one further on).
    /// </summary>
    public (string Path, int SegmentIndex) Resolvable
        => Source is { Length: > 0 } source ? ($"{source}.{Path}", SegmentIndex + 1) : (Path, SegmentIndex);
}

/// <summary>Finds the binding path (if any) at an offset in AXAML text. Text only; types are resolved elsewhere.</summary>
public static class BindingPathLocator
{
    /// <summary>The markup extensions whose path is a property path of the data context.</summary>
    private static readonly HashSet<string> BindingExtensions =
    [
        with(StringComparer.Ordinal),
        "Binding", "CompiledBinding", "ReflectionBinding"
    ];

    /// <summary>
    /// The binding path at <paramref name="offset"/>: the first positional argument of {Binding ...} (or its
    /// Path=...), when the offset is on it. Null anywhere else (other arguments, other extensions, outside).
    /// </summary>
    public static BindingPathAtCaret? Find(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        if (BindingSourceSyntax.ExtensionStart(text, offset) is not { } open)
            return null;

        // {Binding  /  {x:Binding  - the extension's name.
        var nameStart = open + 1;
        while (nameStart < text.Length && text[nameStart] == ' ')
            nameStart++;
        var nameEnd = nameStart;
        while (nameEnd < text.Length && (char.IsLetterOrDigit(text[nameEnd]) || text[nameEnd] is ':' or '_'))
            nameEnd++;
        var name = text[nameStart..nameEnd];
        var colon = name.IndexOf(':');
        if (!BindingExtensions.Contains(colon < 0 ? name : name[(colon + 1)..]))
            return null;

        // Walk the arguments (top-level commas): the one holding the offset, and where the path starts.
        var arguments = BindingSourceSyntax.Arguments(text, nameEnd);
        var argumentStart = nameEnd;
        BindingPathAtCaret? found = null;
        for (var n = 0; n < arguments.Count && found is null; n++)
        {
            var argumentEnd = argumentStart + arguments[n].Length;
            if (offset >= argumentStart && offset <= argumentEnd)
            {
                found = PathIn(text, argumentStart, argumentEnd, offset, isFirst: n == 0);
                if (found is null)
                    return null;
            }
            argumentStart = argumentEnd + 1;
        }

        return found is null ? null : found with { Source = BindingSourceSyntax.SourceOf(arguments) };
    }

    /// <summary>The path in one argument ("Run.Items" or "Path=Run.Items"), if the offset is on it.</summary>
    private static BindingPathAtCaret? PathIn(string text, int start, int end, int offset, bool isFirst)
    {
        var argument = text[start..end];
        var equals = argument.IndexOf('=');
        int pathStart;
        if (equals < 0)
        {
            if (!isFirst)
                return null;   // only the first positional argument is the path
            pathStart = start;
        }
        else if (argument[..equals].Trim() == "Path")
        {
            pathStart = start + equals + 1;
        }
        else
        {
            return null;
        }

        while (pathStart < end && char.IsWhiteSpace(text[pathStart]))
            pathStart++;
        var pathEnd = end;
        while (pathEnd > pathStart && char.IsWhiteSpace(text[pathEnd - 1]))
            pathEnd--;
        if (offset < pathStart || offset > pathEnd || pathEnd == pathStart)
            return null;

        // The part under the offset ("Items[0]", "((vm:Item)Content)"), and in it the property's name.
        var path = text[pathStart..pathEnd];
        var segments = BindingPathSyntax.Split(path);
        var segmentIndex = BindingPathSyntax.IndexAt(segments, offset - pathStart);
        if (segmentIndex < 0)
            return null;
        var segment = segments[segmentIndex];
        return new BindingPathAtCaret(path, segmentIndex, pathStart + segment.NameStart, segment.Name.Length);
    }
}
