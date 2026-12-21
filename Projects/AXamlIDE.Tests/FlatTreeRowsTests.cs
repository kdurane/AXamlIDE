using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using AXamlIDE.Models;

namespace AXamlIDE.Tests;

public sealed class FlatTreeRowsTests
{
    private sealed class Node(string name, params Node[] children) : ITreeNode
    {
        public string Name { get; } = name;
        public ObservableCollection<Node> Children { get; } = [with(children)];
        public IList TreeChildren => Children;

        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded == value)
                    return;
                _isExpanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            }
        }

        private bool _isExpanded;
        public event PropertyChangedEventHandler? PropertyChanged;
        public override string ToString() => Name;
    }

    /// <summary>The rows as "name@depth", for comparing.</summary>
    private static string Rows(FlatTreeRows rows) => string.Join(" ", rows.Select(n => $"{n}@{rows.DepthOf(n)}"));

    private static (FlatTreeRows Rows, ObservableCollection<Node> Roots, Node Sln, Node App, Node Views, Node Core) Tree()
    {
        var views = new Node("Views", new Node("Main.axaml"), new Node("Other.axaml"));
        var app = new Node("App", views, new Node("Program.cs"));
        var core = new Node("Core", new Node("Lib.cs"));
        var sln = new Node("Sln", app, core);
        var roots = new ObservableCollection<Node> { sln };
        return (new FlatTreeRows { Roots = roots }, roots, sln, app, views, core);
    }

    [Fact]
    public void Shows_the_roots_and_what_expanding_opens()
    {
        var (rows, _, sln, app, views, _) = Tree();
        Assert.Equal("Sln@0", Rows(rows));

        sln.IsExpanded = true;
        app.IsExpanded = true;
        Assert.Equal("Sln@0 App@1 Views@2 Program.cs@2 Core@1", Rows(rows));

        views.IsExpanded = true;
        Assert.Equal("Sln@0 App@1 Views@2 Main.axaml@3 Other.axaml@3 Program.cs@2 Core@1", Rows(rows));
    }

    [Fact]
    public void Collapsing_hides_everything_under_it_and_expanding_again_remembers_what_was_open()
    {
        var (rows, _, sln, app, views, _) = Tree();
        sln.IsExpanded = app.IsExpanded = views.IsExpanded = true;

        app.IsExpanded = false;
        Assert.Equal("Sln@0 App@1 Core@1", Rows(rows));

        app.IsExpanded = true;   // Views was left open, as a TreeView remembers it
        Assert.Equal("Sln@0 App@1 Views@2 Main.axaml@3 Other.axaml@3 Program.cs@2 Core@1", Rows(rows));
    }

    [Fact]
    public void Each_change_is_one_range_event_at_the_right_place()
    {
        var (rows, _, sln, app, views, _) = Tree();
        sln.IsExpanded = app.IsExpanded = true;
        var events = new List<NotifyCollectionChangedEventArgs>();
        rows.CollectionChanged += (_, e) => events.Add(e);

        views.IsExpanded = true;
        var added = Assert.Single(events);
        Assert.Equal(NotifyCollectionChangedAction.Add, added.Action);
        Assert.Equal(3, added.NewStartingIndex);
        Assert.Equal(2, added.NewItems!.Count);

        events.Clear();
        app.IsExpanded = false;
        var removed = Assert.Single(events);
        Assert.Equal(NotifyCollectionChangedAction.Remove, removed.Action);
        Assert.Equal(2, removed.OldStartingIndex);
        Assert.Equal(4, removed.OldItems!.Count);
    }

    [Fact]
    public void Children_added_and_removed_under_an_open_node_go_in_their_place()
    {
        var (rows, roots, sln, app, views, core) = Tree();
        sln.IsExpanded = app.IsExpanded = views.IsExpanded = true;

        views.Children.Insert(1, new Node("New.axaml"));
        app.Children.Add(new Node("Last.cs"));
        Assert.Equal("Sln@0 App@1 Views@2 Main.axaml@3 New.axaml@3 Other.axaml@3 Program.cs@2 Last.cs@2 Core@1", Rows(rows));

        app.Children.Remove(views);   // and everything under it
        Assert.Equal("Sln@0 App@1 Program.cs@2 Last.cs@2 Core@1", Rows(rows));
        Assert.False(rows.IsShowing(views));

        core.Children.Add(new Node("Hidden.cs"));   // Core is closed: nothing shows
        Assert.Equal("Sln@0 App@1 Program.cs@2 Last.cs@2 Core@1", Rows(rows));

        roots.Add(new Node("Second"));
        Assert.Equal("Sln@0 App@1 Program.cs@2 Last.cs@2 Core@1 Second@0", Rows(rows));
    }

    [Fact]
    public void Loading_children_swaps_the_placeholder_and_raises_Expanded()
    {
        var folder = new Node("Folder", new Node("Loading..."));
        var rows = new FlatTreeRows { Roots = new ObservableCollection<Node> { folder } };
        var expanded = new List<ITreeNode>();
        rows.Expanded += expanded.Add;

        folder.IsExpanded = true;
        Assert.Equal([folder], expanded);
        Assert.Equal("Folder@0 Loading...@1", Rows(rows));

        folder.Children.Clear();   // as ProjectTreeNode.PopulateAsync does
        folder.Children.Add(new Node("A.cs"));
        folder.Children.Add(new Node("B.cs"));
        Assert.Equal("Folder@0 A.cs@1 B.cs@1", Rows(rows));
    }

    [Fact]
    public void A_node_shown_already_expanded_raises_Expanded_so_it_loads()
    {
        var inner = new Node("Inner", new Node("Loading...")) { IsExpanded = true };
        var outer = new Node("Outer", inner);
        var rows = new FlatTreeRows { Roots = new ObservableCollection<Node> { outer } };
        var expanded = new List<ITreeNode>();
        rows.Expanded += expanded.Add;

        outer.IsExpanded = true;
        Assert.Equal([outer, inner], expanded);
        Assert.Equal(inner, rows.ParentOf(inner.Children[0]));
    }

    [Fact]
    public void Hidden_nodes_are_no_longer_listened_to()
    {
        var (rows, _, sln, app, views, _) = Tree();
        sln.IsExpanded = app.IsExpanded = true;
        sln.IsExpanded = false;

        views.IsExpanded = true;   // hidden: no rows appear
        Assert.Equal("Sln@0", Rows(rows));
        sln.IsExpanded = true;
        Assert.Equal("Sln@0 App@1 Views@2 Main.axaml@3 Other.axaml@3 Program.cs@2 Core@1", Rows(rows));
    }

    [Fact]
    public void New_roots_replace_the_rows()
    {
        var (rows, _, sln, _, _, _) = Tree();
        sln.IsExpanded = true;
        rows.Roots = new ObservableCollection<Node> { new("Other") };
        Assert.Equal("Other@0", Rows(rows));

        sln.IsExpanded = false;   // the old tree no longer matters
        Assert.Equal("Other@0", Rows(rows));
    }
}
