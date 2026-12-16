using System;
using System.Collections;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using AXamlIDE.Models;

namespace AXamlIDE.Views;

/// <summary>
/// A tree shown as a flat, virtualizing list, as Visual Studio's and VS Code's explorers are: only the rows on
/// screen are built, so a big expanded tree opens, scrolls and comes back from another tab at once. (Avalonia's
/// TreeView builds every expanded row, and again each time it's shown.)
///
/// Give it the top-level nodes (<see cref="Roots"/>, <see cref="ITreeNode"/>s); <see cref="FlatTreeRows"/> keeps the
/// rows. Everything else is a ListBox's: ItemTemplate (a plain DataTemplate for one node), SelectedItem and
/// SelectedItems (nodes), SelectionMode, ContainerFromItem, ScrollIntoView, Up/Down/Home/End/PageUp/PageDown. On top:
/// Right opens a node or goes to its first child, Left closes it or goes to its parent, + and - open and close, *
/// opens everything under it that's loaded. Closing a node whose child was selected selects the node.
/// </summary>
public class FlatTreeView : ListBox
{
    public static readonly StyledProperty<IList?> RootsProperty =
        AvaloniaProperty.Register<FlatTreeView, IList?>(nameof(Roots));

    public static readonly StyledProperty<double> IndentProperty =
        AvaloniaProperty.Register<FlatTreeView, double>(nameof(Indent), 16);

    private readonly FlatTreeRows _rows = [];
    private ITreeNode? _selectWhenClosed;   // closing this node hid the selection: select it instead

    public FlatTreeView()
    {
        ItemsSource = _rows;
        // Opening a folder above the selected row moves the selection's index, and a ListBox then scrolls to keep the
        // selection in view: the folder ran off the top. A tree opens downwards and stays put (VS, VS Code). The
        // arrow keys still scroll to the row they move to, and the explorer scrolls to what it selects itself.
        AutoScrollToSelectedItem = false;
        _rows.Expanded += node => NodeExpanded?.Invoke(this, node);
        _rows.NodeChanged += OnNodeChanged;
        _rows.Collapsing += node =>
        {
            if (SelectedItems?.OfType<ITreeNode>().Any(selected => IsUnder(selected, node)) == true)
                _selectWhenClosed = node;
        };
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    /// <summary>The top-level nodes (an ObservableCollection, say, of <see cref="ITreeNode"/>s).</summary>
    public IList? Roots
    {
        get => GetValue(RootsProperty);
        set => SetValue(RootsProperty, value);
    }

    /// <summary>How far each level is indented.</summary>
    public double Indent
    {
        get => GetValue(IndentProperty);
        set => SetValue(IndentProperty, value);
    }

    /// <summary>
    /// Which nodes a double click on the row opens or closes (null: every node with children). The explorer leaves
    /// files out: a double click opens the file, even one with files nested under it (VS).
    /// </summary>
    public Func<ITreeNode, bool>? ExpandsOnDoubleClick { get; set; }

    /// <summary>A node is showing expanded (opened, or shown already open): load its children if they aren't yet.</summary>
    public event EventHandler<ITreeNode>? NodeExpanded;

    /// <summary>The node a showing node is under (null for a root).</summary>
    public ITreeNode? ParentOf(ITreeNode node) => _rows.ParentOf(node);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RootsProperty)
            _rows.Roots = change.GetNewValue<IList?>();
        else if (change.Property == IndentProperty)
            foreach (var node in _rows)
                OnNodeChanged(node);
    }

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
        => NeedsContainer<FlatTreeViewItem>(item, out recycleKey);

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
        => new FlatTreeViewItem();

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if (container is FlatTreeViewItem row && item is ITreeNode node)
            Show(row, node);
    }

    private void Show(FlatTreeViewItem row, ITreeNode node)
        => row.Show(_rows.DepthOf(node), Indent, node.TreeChildren.Count > 0, node.IsExpanded);

    private void OnNodeChanged(ITreeNode node)
    {
        if (ContainerFromItem(node) is FlatTreeViewItem row)
            Show(row, node);
        if (ReferenceEquals(node, _selectWhenClosed))
        {
            _selectWhenClosed = null;
            if (!node.IsExpanded)
                SelectedItem = node;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Handled || e.Source is TextBox || e.KeyModifiers != KeyModifiers.None || SelectedItem is not ITreeNode node)
        {
            base.OnKeyDown(e);
            return;
        }

        var hasChildren = node.TreeChildren.Count > 0;
        switch (e.Key)
        {
            case Key.Right when hasChildren && !node.IsExpanded:
            case Key.Add when hasChildren:
                node.IsExpanded = true;
                break;
            case Key.Right when hasChildren && node.TreeChildren[0] is ITreeNode first:
                Select(first);
                break;
            case Key.Left when node.IsExpanded:
            case Key.Subtract when node.IsExpanded:
                node.IsExpanded = false;
                break;
            case Key.Left when ParentOf(node) is { } parent:
                Select(parent);
                break;
            case Key.Multiply:
                ExpandAll(node);
                break;
            default:
                base.OnKeyDown(e);
                return;
        }
        e.Handled = true;
    }

    /// <summary>Select one node and give its row the focus, as moving with the arrow keys does.</summary>
    private void Select(ITreeNode node)
    {
        SelectedItem = node;
        ScrollIntoView(node);
        ContainerFromItem(node)?.Focus(NavigationMethod.Directional);
    }

    private bool IsUnder(ITreeNode node, ITreeNode ancestor)
    {
        for (var parent = ParentOf(node); parent is not null; parent = ParentOf(parent))
            if (ReferenceEquals(parent, ancestor))
                return true;
        return false;
    }

    private static void ExpandAll(ITreeNode node)
    {
        if (node.TreeChildren.Count == 0)
            return;
        node.IsExpanded = true;
        foreach (var child in node.TreeChildren.OfType<ITreeNode>().ToList())
            ExpandAll(child);
    }
}
