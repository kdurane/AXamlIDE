using System;
using System.Collections.Generic;
using System.Linq;

namespace AXamlIDE.Services.Workspace;

/// <summary>
/// AXAML that names a type the workspace's C# doesn't declare (any more): &lt;local:OldName/&gt; left behind by a
/// rename or a delete. The XAML compiler fails on it, and the previewer only crashes with "no precompiled XAML",
/// so this finds the line to fix. Only prefixes mapped to namespaces the workspace declares types in are checked:
/// a library's namespace (Avalonia's, a NuGet package's) isn't ours to know.
/// </summary>
public static class XamlMissingTypes
{
    /// <summary>A use of <paramref name="Prefix"/>:<paramref name="Name"/> at a 1-based line and column.</summary>
    public sealed record Use(string Path, int Line, int Column, string Prefix, string Name, string Namespace);

    /// <summary>Every prefixed use of an undeclared type in <paramref name="axamlFiles"/>, in file order.</summary>
    public static IReadOnlyList<Use> Find(IEnumerable<(string Path, string Text)> codeFiles, IEnumerable<(string Path, string Text)> axamlFiles)
    {
        var declared = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (_, text) in codeFiles)
        {
            if (CSharpText.Namespace(text) is not { } ns)
                continue;
            if (!declared.TryGetValue(ns.Name, out var types))
                declared[ns.Name] = types = new HashSet<string>(StringComparer.Ordinal);
            types.UnionWith(CSharpText.DeclaredTypes(text));
        }

        var missing = new List<Use>();
        foreach (var (path, text) in axamlFiles)
            foreach (var xmlns in XamlText.Namespaces(text).DistinctBy(x => x.Prefix))
            {
                if (!declared.TryGetValue(xmlns.Namespace, out var types))
                    continue;
                foreach (var (at, name) in PrefixedNames(text, xmlns.Prefix))
                    if (!types.Contains(name) && !types.Contains(name + "Extension"))   // {local:Foo} is FooExtension
                    {
                        var (line, column) = LineAndColumn(text, at);
                        missing.Add(new Use(path, line, column, xmlns.Prefix, name, xmlns.Namespace));
                    }
            }
        return missing;
    }

    /// <summary>Each <c>prefix:Name</c> and <c>prefix|Name</c> (style selectors): where it starts, and Name (Foo in local:Foo.Bar).</summary>
    private static IEnumerable<(int At, string Name)> PrefixedNames(string text, string prefix)
    {
        foreach (var at in Words.Find(text, prefix))
        {
            var separator = at + prefix.Length;
            if (separator >= text.Length || text[separator] is not (':' or '|')
                || (at > 0 && text[at - 1] is ':' or '.' or '|'))   // xmlns:local=, or part of a longer name
                continue;
            var start = separator + 1;
            var end = start;
            while (end < text.Length && Words.IsIdentifierChar(text[end]))
                end++;
            if (end > start && !char.IsDigit(text[start]))
                yield return (at, text[start..end]);
        }
    }

    private static (int Line, int Column) LineAndColumn(string text, int offset)
    {
        var lineStart = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        return (text.AsSpan(0, lineStart).Count('\n') + 1, offset - lineStart + 1);
    }
}
