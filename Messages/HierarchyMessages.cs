using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Messages;

/// <summary>Which way the Hierarchy panel's tree goes from its root.</summary>
public enum HierarchyKind
{
    /// <summary>Who calls the method (VS's "Calls To").</summary>
    Callers,
    /// <summary>What the method calls (VS's "Calls From").</summary>
    Callees,
    /// <summary>The type's base class and interfaces, and theirs.</summary>
    BaseTypes,
    /// <summary>The types that derive from or implement the type.</summary>
    DerivedTypes
}

/// <summary>Show <paramref name="Item"/>'s call or type hierarchy in the Hierarchy panel (HierarchyViewModel).</summary>
/// <param name="Client">The language server that found the item: it's asked for the rest of the tree.</param>
public sealed record ShowHierarchyMessage(LspClient Client, LspHierarchyItem Item, HierarchyKind Kind);
