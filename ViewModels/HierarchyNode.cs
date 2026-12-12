using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using AXamlIDE.Services.Lsp;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AXamlIDE.ViewModels;

/// <summary>
/// One row of the Hierarchy panel: a method or type, with its children (callers, callees, base or derived types)
/// asked for the first time it's expanded. A "Loading..." row stands in for them until then, so it has an arrow.
/// </summary>
public sealed partial class HierarchyNode : ObservableObject
{
    private readonly Func<HierarchyNode, System.Threading.Tasks.Task>? _loadChildren;
    private bool _loaded;

    /// <param name="callSitesUri">The file <paramref name="callSites"/> are in: the caller's.</param>
    public HierarchyNode(LspHierarchyItem item, string? callSitesUri, IReadOnlyList<HierarchyCallSite> callSites,
        Func<HierarchyNode, System.Threading.Tasks.Task> loadChildren)
    {
        Item = item;
        CallSitesUri = callSitesUri;
        CallSites = callSites;
        _loadChildren = loadChildren;
        Children.Add(Placeholder("Loading..."));
    }

    private HierarchyNode(string message)
    {
        Message = message;
        CallSites = [];
        _loaded = true;
    }

    /// <summary>A row that's only text: "Loading...", "No callers", an error.</summary>
    public static HierarchyNode Placeholder(string message) => new(message);

    public LspHierarchyItem? Item { get; }

    /// <summary>Set on a placeholder row.</summary>
    public string? Message { get; }

    public bool IsPlaceholder => Item is null;

    public string Name => Item?.Name ?? Message ?? "";

    /// <summary>
    /// Where it is: Roslyn's detail is the containing type, which a member's name already starts with
    /// ("OrderService.PlaceOrder(Order)"), so then only the namespace is left of it.
    /// </summary>
    public string? Detail => Item is null ? null : ShortDetail(Item.Name, Item.Detail);

    internal static string? ShortDetail(string name, string? detail)
    {
        if (string.IsNullOrEmpty(detail))
            return null;
        var dot = detail.LastIndexOf('.');
        var type = dot < 0 ? detail : detail[(dot + 1)..];
        return name.StartsWith(type + ".", StringComparison.Ordinal)
            ? dot < 0 ? null : detail[..dot]
            : detail;
    }

    public string? IconKey => Item is null ? null : SymbolIcons.ForSymbolKind(Item.Kind);

    public string? CallSitesUri { get; }

    /// <summary>Where this node's calls are (for callers, in the caller; for callees, in the parent): VS's Call Sites list.</summary>
    public IReadOnlyList<HierarchyCallSite> CallSites { get; }

    /// <summary>"(3)" when there's more than one call site.</summary>
    public string? CallCountText => CallSites.Count > 1 ? $"({CallSites.Count})" : null;

    public ObservableCollection<HierarchyNode> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    partial void OnIsExpandedChanged(bool value)
    {
        if (value && !_loaded && _loadChildren is not null)
        {
            _loaded = true;
            _ = _loadChildren(this);
        }
    }

    /// <summary>Ask again next time it's expanded (Refresh).</summary>
    public void Reset()
    {
        _loaded = false;
        Children.Clear();
        Children.Add(Placeholder("Loading..."));
    }
}

/// <summary>One call: where it is, and that line's text.</summary>
public sealed record HierarchyCallSite(LspRange Range, string LineText)
{
    public int LineNumber => Range.StartLine + 1;
}
