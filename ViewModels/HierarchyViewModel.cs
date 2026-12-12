using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Editor;
using AXamlIDE.Services.Lsp;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>
/// The Hierarchy panel: Visual Studio's Call Hierarchy and Rider's Type Hierarchy in one. The root is the method or
/// type the command was run on; its children are its callers or callees (or base or derived types), each expandable
/// in turn, asked of the language server as they're opened. The toolbar switches direction on the same root; the
/// selected caller's call sites are listed beside the tree.
/// </summary>
public sealed partial class HierarchyViewModel : ObservableObject, IRecipient<ShowHierarchyMessage>
{
    private readonly IMessenger _messenger;
    private readonly NavigationService _navigator;
    private readonly DocumentManager _documents;
    private LspClient? _client;
    private LspHierarchyItem? _root;
    private int _generation;   // bumped on each rebuild: answers for an older tree are dropped

    public HierarchyViewModel(IMessenger messenger, NavigationService navigator, DocumentManager documents)
    {
        _messenger = messenger;
        _navigator = navigator;
        _documents = documents;
        messenger.RegisterAll(this);
    }

    public ObservableCollection<HierarchyNode> Roots { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCalls), nameof(IsTypes), nameof(ShowsCallers), nameof(ShowsCallees),
        nameof(ShowsBaseTypes), nameof(ShowsDerivedTypes), nameof(Heading))]
    public partial HierarchyKind Kind { get; set; } = HierarchyKind.Callers;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCallSites))]
    public partial HierarchyNode? SelectedNode { get; set; }

    public bool IsCalls => Kind is HierarchyKind.Callers or HierarchyKind.Callees;
    public bool IsTypes => !IsCalls;
    public bool ShowsCallers => Kind == HierarchyKind.Callers;
    public bool ShowsCallees => Kind == HierarchyKind.Callees;
    public bool ShowsBaseTypes => Kind == HierarchyKind.BaseTypes;
    public bool ShowsDerivedTypes => Kind == HierarchyKind.DerivedTypes;
    public bool IsEmpty => _root is null;
    public bool HasCallSites => SelectedNode is { CallSites.Count: > 0 };

    /// <summary>"Calls to 'Save'", "Types derived from 'ViewModelBase'"...</summary>
    public string Heading => _root is null ? "" : Kind switch
    {
        HierarchyKind.Callers => $"Calls to '{_root.Name}'",
        HierarchyKind.Callees => $"Calls from '{_root.Name}'",
        HierarchyKind.BaseTypes => $"Base types of '{_root.Name}'",
        _ => $"Types derived from '{_root.Name}'"
    };

    public void Receive(ShowHierarchyMessage message)
    {
        _client = message.Client;
        _root = message.Item;
        Kind = message.Kind;
        Rebuild();
        _messenger.Send(new ShowToolTabMessage(ToolTab.Hierarchy));
    }

    [RelayCommand]
    private void Show(HierarchyKind kind)
    {
        if (Kind == kind && Roots.Count > 0)
        {
            // A click on the chosen tab unticks its ToggleButton: tick it again.
            OnPropertyChanged(nameof(ShowsCallers));
            OnPropertyChanged(nameof(ShowsCallees));
            OnPropertyChanged(nameof(ShowsBaseTypes));
            OnPropertyChanged(nameof(ShowsDerivedTypes));
            return;
        }
        Kind = kind;
        Rebuild();
    }

    /// <summary>Ask again from the root (after edits), keeping the direction.</summary>
    [RelayCommand]
    private void Refresh() => Rebuild();

    [RelayCommand]
    private void Clear()
    {
        _generation++;
        _root = null;
        _client = null;
        Roots.Clear();
        SelectedNode = null;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Heading));
    }

    /// <summary>
    /// Double-click (or Enter): to the first call when there are call sites (VS goes to the call), else to the
    /// declaration.
    /// </summary>
    [RelayCommand]
    private Task Open(HierarchyNode? node)
    {
        if (node?.Item is not { } item)
            return Task.CompletedTask;
        return node is { CallSitesUri: { } uri, CallSites.Count: > 0 }
            ? GoToAsync(uri, node.CallSites[0].Range)
            : GoToAsync(item.Uri, item.SelectionRange);
    }

    [RelayCommand]
    private Task GoToDeclaration(HierarchyNode? node)
        => node?.Item is { } item ? GoToAsync(item.Uri, item.SelectionRange) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenCallSite(HierarchyCallSite? site)
        => site is not null && SelectedNode?.CallSitesUri is { } uri ? GoToAsync(uri, site.Range) : Task.CompletedTask;

    /// <summary>For the designer (SampleData): a root with its children already there, no language server.</summary>
    internal void ShowForDesign(LspHierarchyItem root, HierarchyKind kind, params HierarchyNode[] children)
    {
        _root = root;
        Kind = kind;
        Rebuild();
        Roots[0].Children.Clear();
        foreach (var child in children)
            Roots[0].Children.Add(child);
        SelectedNode = children.Length > 0 ? children[0] : Roots[0];
    }

    private void Rebuild()
    {
        _generation++;
        Roots.Clear();
        SelectedNode = null;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Heading));
        if (_root is null)
            return;
        var root = new HierarchyNode(_root, null, [], LoadChildrenAsync);
        Roots.Add(root);
        root.IsExpanded = true;
        SelectedNode = root;
    }

    private async Task LoadChildrenAsync(HierarchyNode node)
    {
        if (_client is not { } client || node.Item is not { } item)
            return;
        var kind = Kind;
        var generation = _generation;
        List<HierarchyNode> children;
        try
        {
            children = kind switch
            {
                HierarchyKind.Callers => [.. (await client.IncomingCallsAsync(item))
                    .Select(call => Node(call.Item, call.Item.Uri, call.FromRanges))],
                HierarchyKind.Callees => [.. (await client.OutgoingCallsAsync(item))
                    .Select(call => Node(call.Item, item.Uri, call.FromRanges))],
                HierarchyKind.BaseTypes => [.. (await client.SupertypesAsync(item)).Select(type => Node(type, null, []))],
                _ => [.. (await client.SubtypesAsync(item)).Select(type => Node(type, null, []))]
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            children = [HierarchyNode.Placeholder($"Couldn't ask the language server: {ex.Message}")];
        }
        if (generation != _generation)
            return;   // switched direction or root while asking

        node.Children.Clear();
        if (children.Count == 0)
            node.Children.Add(HierarchyNode.Placeholder(kind switch
            {
                HierarchyKind.Callers => "No callers",
                HierarchyKind.Callees => "No calls",
                HierarchyKind.BaseTypes => "No base types in the solution",
                _ => "No derived types in the solution"
            }));
        foreach (var child in children.OrderBy(c => c.Detail, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.Ordinal))
            node.Children.Add(child);
    }

    private HierarchyNode Node(LspHierarchyItem item, string? callSitesUri, IReadOnlyList<LspRange> ranges)
    {
        var lines = callSitesUri is null || ranges.Count == 0 ? null : LinesOf(callSitesUri);
        IReadOnlyList<HierarchyCallSite> sites = [.. ranges.OrderBy(r => r.StartLine).ThenBy(r => r.StartChar)
            .Select(range => new HierarchyCallSite(range,
                lines is not null && range.StartLine < lines.Length ? lines[range.StartLine].Trim() : ""))];
        return new HierarchyNode(item, callSitesUri, sites, LoadChildrenAsync);
    }

    /// <summary>The file's lines, from its open tab when it has one (unsaved edits), else from disk; null for neither.</summary>
    private string[]? LinesOf(string uri)
    {
        if (FileUris.ToPath(uri) is not { } path)
            return null;
        try
        {
            var text = _documents.Find(path)?.Document.Text ?? (File.Exists(path) ? File.ReadAllText(path) : null);
            return text?.Split('\n');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task GoToAsync(string uri, LspRange range)
    {
        var location = new LspLocation(uri, range);
        if (!LspHelpers.IsSourceGenerated(uri))
        {
            _navigator.ToLocation(location);
            return;
        }
        if (_client is not null && await _client.SourceGeneratedTextAsync(uri) is { } text)
            _navigator.ToGeneratedLocation(location, text);
    }
}
