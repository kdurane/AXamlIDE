using System;
using System.Collections.Generic;
using System.Linq;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Services.Navigation;

/// <summary>
/// One entry of a file's outline: a C# namespace, type or member, or an AXAML element. <see cref="Start"/> to
/// <see cref="End"/> is all of it; <see cref="NavigationOffset"/> is where going to it puts the caret (the name).
/// </summary>
public sealed class OutlineNode
{
    public required string Name { get; init; }
    /// <summary>The LSP SymbolKind for C#; 0 for an AXAML element.</summary>
    public int Kind { get; init; }
    public required int Start { get; init; }
    public required int End { get; init; }
    public required int NavigationOffset { get; init; }
    public OutlineNode? Parent { get; internal set; }
    public List<OutlineNode> Children { get; } = [];

    /// <summary>How many entries it's inside (0 at the top).</summary>
    public int Depth => Parent is null ? 0 : Parent.Depth + 1;

    /// <summary>The symbol icon (Icon.Symbol.Class...); null for AXAML elements and unknown kinds.</summary>
    public string? IconKey => Kind == 0 ? null : SymbolIcons.ForSymbolKind(Kind);

    public bool IsType => Kind is LspSymbolKind.Class or LspSymbolKind.Interface or LspSymbolKind.Enum or LspSymbolKind.Struct;
    public bool IsNamespace => Kind is LspSymbolKind.Namespace or LspSymbolKind.Module;

    /// <summary>A type's name with the types it's nested in: "Outer.Inner".</summary>
    public string QualifiedTypeName
        => Parent is { IsType: true } parent ? parent.QualifiedTypeName + "." + Name : Name;

    /// <summary>How the navigation bar lists it: types with their outer types, everything else by name.</summary>
    public string ListName => IsType ? QualifiedTypeName : Name;

    public bool Contains(int offset) => offset >= Start && offset <= End;

    public override string ToString() => Name;
}

/// <summary>What the navigation bar shows for a caret position. Selected entries are null when the caret isn't in one.</summary>
public sealed record NavigationBarState(
    IReadOnlyList<OutlineNode> Types,
    OutlineNode? SelectedType,
    IReadOnlyList<OutlineNode> Members,
    OutlineNode? SelectedMember,
    IReadOnlyList<OutlineNode> Path);

/// <summary>
/// Builds a file's outline as a tree (the language server lists C# symbols flat, each with its range; AXAML comes from
/// <see cref="XamlElementTree"/>), and answers what the editor's navigation bar shows for a caret: the types in the
/// file and the one the caret is in, that type's members and the caret's, and the path of entries down to the caret
/// (the breadcrumbs).
/// </summary>
public static class OutlineTree
{
    /// <summary>
    /// The tree of flat entries, by their ranges: one inside another's range is its child. Entries come in any
    /// order; children keep the order they appear in the file.
    /// </summary>
    public static IReadOnlyList<OutlineNode> Build(IEnumerable<OutlineNode> entries)
    {
        var roots = new List<OutlineNode>();
        var open = new Stack<OutlineNode>();
        foreach (var node in entries.OrderBy(n => n.Start).ThenByDescending(n => n.End))
        {
            while (open.Count > 0 && !(node.Start >= open.Peek().Start && node.End <= open.Peek().End))
                open.Pop();
            if (open.TryPeek(out var parent))
            {
                node.Parent = parent;
                parent.Children.Add(node);
            }
            else
                roots.Add(node);
            open.Push(node);
        }
        return roots;
    }

    /// <summary>The outline of an AXAML file: its elements, named "Button" or "Button Save" (with its x:Name or Name).</summary>
    public static IReadOnlyList<OutlineNode> FromXaml(IReadOnlyList<XamlElement> roots)
    {
        var result = new List<OutlineNode>();
        foreach (var root in roots)
            result.Add(FromXaml(root, null));
        return result;

        static OutlineNode FromXaml(XamlElement element, OutlineNode? parent)
        {
            var name = element.Attribute("x:Name")?.Value ?? element.Attribute("Name")?.Value;
            var node = new OutlineNode
            {
                Name = string.IsNullOrEmpty(name) ? element.LocalName : element.LocalName + " " + name,
                Start = element.Start,
                End = element.End,
                NavigationOffset = element.Start + 1,   // on the element's name, after the '<'
                Parent = parent
            };
            foreach (var child in element.Children)
                node.Children.Add(FromXaml(child, node));
            return node;
        }
    }

    /// <summary>Every entry, parents before their children, in file order.</summary>
    public static IEnumerable<OutlineNode> Flatten(IEnumerable<OutlineNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children))
                yield return child;
        }
    }

    /// <summary>The entries A–Z by how the navigation bar lists them (case ignored; ties keep file order).</summary>
    public static IReadOnlyList<OutlineNode> ByName(IEnumerable<OutlineNode> nodes)
        => nodes.OrderBy(node => node.ListName, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The entries the caret is inside, outermost first.</summary>
    public static IReadOnlyList<OutlineNode> PathAt(IReadOnlyList<OutlineNode> roots, int offset)
    {
        var path = new List<OutlineNode>();
        var level = roots;
        while (level.FirstOrDefault(node => node.Contains(offset)) is { } inside)
        {
            path.Add(inside);
            level = inside.Children;
        }
        return path;
    }

    /// <summary>
    /// The C# navigation bar: every type in the file (nested ones as Outer.Inner), the innermost type around the caret
    /// (or the first type when the caret is outside them all), that type's members, and the member around the caret.
    /// </summary>
    public static NavigationBarState NavigationBar(IReadOnlyList<OutlineNode> roots, int offset)
    {
        var all = Flatten(roots).ToList();
        var types = all.Where(node => node.IsType).ToList();
        var path = PathAt(roots, offset);
        var selectedType = path.LastOrDefault(node => node.IsType);
        var members = (selectedType ?? types.FirstOrDefault())?.Children.Where(node => !node.IsType && !node.IsNamespace).ToList()
                      ?? [];
        var selectedMember = selectedType is null ? null : path.SkipWhile(node => node != selectedType).Skip(1).FirstOrDefault(node => !node.IsType);
        return new NavigationBarState(types, selectedType ?? types.FirstOrDefault(), members, selectedMember, path);
    }
}
