using System;
using System.Collections.Generic;

namespace AXamlIDE.CompletionEngine.Completion;

/// <summary>
/// One part of a binding path, between the dots outside brackets: <c>Items[0]</c>, <c>((vm:Item)Content)</c>,
/// <c>(Grid.Row)</c>, or a source (<c>$parent[ListBox]</c>, <c>#name</c>, kept whole in <see cref="Name"/>).
/// </summary>
/// <param name="Start">Where the part starts in the path.</param>
/// <param name="End">Where it ends (the next dot, or the path's end).</param>
/// <param name="Name">The property it names (for a source, the whole source).</param>
/// <param name="NameStart">Where that name starts in the path.</param>
/// <param name="CastType">The type the value is cast to: <c>((vm:Item)Content)</c> or <c>(vm:Item)Content</c>.</param>
/// <param name="AttachedOwner">An attached property's owner: <c>(Grid.Row)</c>.</param>
/// <param name="Indexers">How many <c>[...]</c> follow the name: each one is the collection's item.</param>
public sealed record BindingPathSegment(
    int Start, int End, string Name, int NameStart, string? CastType = null, string? AttachedOwner = null, int Indexers = 0);

/// <summary>
/// Avalonia's binding path syntax, read leniently (a path being typed is often unfinished): property names,
/// indexers, casts, attached properties, the <c>!</c> (not) and <c>^</c> (stream) operators, and the
/// <c>$self</c> / <c>$parent</c> / <c>#name</c> sources at the start.
/// </summary>
public static class BindingPathSyntax
{
    public static IReadOnlyList<BindingPathSegment> Split(string path)
    {
        var segments = new List<BindingPathSegment>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i <= path.Length; i++)
        {
            var c = i < path.Length ? path[i] : '\0';
            if (c is '(' or '[')
                depth++;
            else if (c is ')' or ']')
                depth = Math.Max(0, depth - 1);
            else if (i == path.Length || (c == '.' && depth == 0))
            {
                segments.Add(Read(path, start, i, isFirst: segments.Count == 0));
                start = i + 1;
            }
        }
        return segments;
    }

    /// <summary>The segment the offset (in the path) is on: the one whose start..end holds it; -1 for none.</summary>
    public static int IndexAt(IReadOnlyList<BindingPathSegment> segments, int offset)
    {
        for (var i = 0; i < segments.Count; i++)
            if (offset >= segments[i].Start && offset <= segments[i].End)
                return i;
        return -1;
    }

    /// <summary>
    /// The item type's full name of a collection type's full name, as metadata writes them: "Foo[]" is Foo,
    /// "List`1&lt;Foo&gt;" is Foo, a dictionary's is its value type. Null when it isn't one of those.
    /// </summary>
    public static string? ItemTypeName(string typeFullName)
    {
        if (typeFullName.EndsWith("[]", StringComparison.Ordinal))
            return typeFullName[..^2];
        var open = typeFullName.IndexOf('<');
        if (open < 0 || !typeFullName.EndsWith('>'))
            return null;
        // The last argument at the top level (a dictionary's value).
        var depth = 0;
        var lastStart = open + 1;
        for (var i = open + 1; i < typeFullName.Length - 1; i++)
        {
            if (typeFullName[i] == '<')
                depth++;
            else if (typeFullName[i] == '>')
                depth--;
            else if (typeFullName[i] == ',' && depth == 0)
                lastStart = i + 1;
        }
        var item = typeFullName[lastStart..^1].Trim();
        return item.Length > 0 ? item : null;
    }

    private static BindingPathSegment Read(string path, int start, int end, bool isFirst)
    {
        // Leading whitespace and the not operator ("!IsBusy", "!!Items.Count").
        var from = start;
        while (from < end && (path[from] == '!' || char.IsWhiteSpace(path[from])))
            from++;
        var to = end;
        while (to > from && char.IsWhiteSpace(path[to - 1]))
            to--;

        // A source is kept whole: its brackets ($parent[ListBox;1]) aren't indexers.
        if (isFirst && from < to && path[from] is '$' or '#')
            return new BindingPathSegment(start, end, path[from..to], from);

        // Trailing stream operators and indexers: "Items[0]", "Grid[1][2]", "Task^".
        var indexers = 0;
        while (to > from)
        {
            if (path[to - 1] == '^')
            {
                to--;
                continue;
            }
            if (path[to - 1] != ']' || MatchingOpen(path, from, to - 1, '[', ']') is not { } open)
                break;
            indexers++;
            to = open;
        }

        var (name, nameStart, castType, attachedOwner) = ReadName(path, from, to);
        return new BindingPathSegment(start, end, name, nameStart, castType, attachedOwner, indexers);
    }

    /// <summary>"Name", "(Type)Name", "((Type)Name)" or "(Owner.Name)" between from and to.</summary>
    private static (string Name, int NameStart, string? CastType, string? AttachedOwner) ReadName(string path, int from, int to)
    {
        if (from >= to || path[from] != '(')
            return (path[from..to], from, null, null);

        var close = MatchingClose(path, from, to);
        if (close < 0)
            return (path[from..to], from, null, null);   // still being typed
        if (close + 1 < to)
        {
            // (Type)Name: a cast of the property's value.
            var name = ReadName(path, close + 1, to);
            return (name.Name, name.NameStart, path[(from + 1)..close].Trim(), name.AttachedOwner);
        }

        var innerFrom = from + 1;
        while (innerFrom < close && char.IsWhiteSpace(path[innerFrom]))
            innerFrom++;
        if (innerFrom < close && path[innerFrom] == '(')
            return ReadName(path, innerFrom, close);   // ((Type)Name)

        // (Owner.Name) or (ns:Owner.Name): an attached property.
        var dot = path.LastIndexOf('.', close - 1, close - innerFrom);
        return dot < 0
            ? (path[innerFrom..close].Trim(), innerFrom, null, null)
            : (path[(dot + 1)..close].Trim(), dot + 1, null, path[innerFrom..dot].Trim());
    }

    /// <summary>The ')' that closes the '(' at <paramref name="open"/>, before <paramref name="to"/>; -1 for none.</summary>
    private static int MatchingClose(string path, int open, int to)
    {
        var depth = 0;
        for (var i = open; i < to; i++)
        {
            if (path[i] == '(')
                depth++;
            else if (path[i] == ')' && --depth == 0)
                return i;
        }
        return -1;
    }

    /// <summary>The opening bracket matching the closing one at <paramref name="close"/>, not before <paramref name="from"/>.</summary>
    private static int? MatchingOpen(string path, int from, int close, char open, char closeChar)
    {
        var depth = 0;
        for (var i = close; i >= from; i--)
        {
            if (path[i] == closeChar)
                depth++;
            else if (path[i] == open && --depth == 0)
                return i;
        }
        return null;
    }
}
