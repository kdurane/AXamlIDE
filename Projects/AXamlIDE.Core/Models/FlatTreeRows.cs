using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

namespace AXamlIDE.Models;

/// <summary>
/// A tree shown as a flat list (as VS Code's and Visual Studio's explorers do): every node that's showing, in order,
/// each knowing its depth. A virtualizing list shows it, so only the rows on screen are ever built (an Avalonia
/// TreeView builds every expanded row, and again each time it's shown).
///
/// Kept up to date in place, never rebuilt: expanding a node inserts the rows under it, collapsing removes them,
/// and a change to a showing node's children adds or removes just those rows. Each change is one CollectionChanged
/// for the whole range, so the list keeps its scroll position and selection.
///
/// It listens to the nodes that are showing (their IsExpanded and children) and to the roots, and to nothing else.
/// A node may only appear once in the tree.
/// </summary>
public sealed class FlatTreeRows : IList, IReadOnlyList<ITreeNode>, INotifyCollectionChanged, INotifyPropertyChanged
{
    private readonly List<ITreeNode> _rows = [];
    private readonly Dictionary<ITreeNode, (int Depth, ITreeNode? Parent)> _showing = new(ReferenceEqualityComparer.Instance);
    private IList? _roots;

    public event NotifyCollectionChangedEventHandler? CollectionChanged;
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>A node is showing expanded (just expanded, or shown already expanded): the time to load its children.</summary>
    public event Action<ITreeNode>? Expanded;

    /// <summary>A showing node is about to close: its rows are still there (and may be selected).</summary>
    public event Action<ITreeNode>? Collapsing;

    /// <summary>A showing node was expanded or collapsed, or its children changed (whether it has an arrow).</summary>
    public event Action<ITreeNode>? NodeChanged;

    /// <summary>The top-level nodes (raising CollectionChanged if they change), always shown.</summary>
    public IList? Roots
    {
        get => _roots;
        set
        {
            if (ReferenceEquals(_roots, value))
                return;
            if (_roots is INotifyCollectionChanged oldRoots)
                oldRoots.CollectionChanged -= OnRootsChanged;
            _roots = value;
            if (_roots is INotifyCollectionChanged newRoots)
                newRoots.CollectionChanged += OnRootsChanged;
            RebuildAll();
        }
    }

    /// <summary>How deep a showing node is (roots are 0), or -1 when it isn't showing.</summary>
    public int DepthOf(ITreeNode node) => _showing.TryGetValue(node, out var info) ? info.Depth : -1;

    /// <summary>The node a showing node is under (null for a root or a node that isn't showing).</summary>
    public ITreeNode? ParentOf(ITreeNode node) => _showing.TryGetValue(node, out var info) ? info.Parent : null;

    public bool IsShowing(ITreeNode node) => _showing.ContainsKey(node);

    // ---------------------------------------------------------------- changes

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ITreeNode.IsExpanded) || sender is not ITreeNode node || !_showing.ContainsKey(node))
            return;
        var index = _rows.IndexOf(node);
        if (node.IsExpanded)
        {
            if (index + 1 < _rows.Count && DepthOf(_rows[index + 1]) > DepthOf(node))
                return;   // already showing its rows
            var expanded = new List<ITreeNode> { node };
            Insert(index + 1, Flatten(node.TreeChildren, DepthOf(node) + 1, node, expanded));
            NodeChanged?.Invoke(node);
            RaiseExpanded(expanded);
        }
        else
        {
            Collapsing?.Invoke(node);
            RemoveRange(index + 1, BlockEnd(index) - index - 1);
            NodeChanged?.Invoke(node);
        }
    }

    private void OnRootsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnChildrenChanged(null, e);

    private void OnNodeChildrenChanged(ITreeNode parent, NotifyCollectionChangedEventArgs e) => OnChildrenChanged(parent, e);

    /// <summary>Children of a showing node (or the roots, for null) changed: show the change if the node is open.</summary>
    private void OnChildrenChanged(ITreeNode? parent, NotifyCollectionChangedEventArgs e)
    {
        if (parent is not null)
        {
            if (!_showing.ContainsKey(parent))
                return;
            if (!parent.IsExpanded)
            {
                NodeChanged?.Invoke(parent);   // only its arrow can change
                return;
            }
        }

        var children = parent is null ? _roots : parent.TreeChildren;
        var depth = parent is null ? 0 : DepthOf(parent) + 1;
        var expanded = new List<ITreeNode>();
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewItems is not null && e.NewStartingIndex >= 0 && children is not null:
                for (var i = 0; i < e.NewItems.Count; i++)
                {
                    if (e.NewItems[i] is not ITreeNode added || _showing.ContainsKey(added))
                        continue;
                    var at = e.NewStartingIndex + i;
                    var row = at == 0
                        ? (parent is null ? 0 : _rows.IndexOf(parent) + 1)
                        : RowAfter(children[at - 1] as ITreeNode, parent);
                    Insert(row, Flatten(new[] { added }, depth, parent, expanded));
                }
                break;
            case NotifyCollectionChangedAction.Remove when e.OldItems is not null:
                foreach (var removed in e.OldItems.OfType<ITreeNode>())
                {
                    if (!_showing.ContainsKey(removed))
                        continue;
                    var index = _rows.IndexOf(removed);
                    RemoveRange(index, BlockEnd(index) - index);
                }
                break;
            default:
                // Replace, Move, Reset: show this node's children afresh.
                if (parent is null)
                {
                    RebuildAll();
                    return;
                }
                var start = _rows.IndexOf(parent);
                RemoveRange(start + 1, BlockEnd(start) - start - 1);
                Insert(start + 1, Flatten(children!, depth, parent, expanded));
                break;
        }
        if (parent is not null)
            NodeChanged?.Invoke(parent);
        RaiseExpanded(expanded);
    }

    /// <summary>The row just after a showing node and everything shown under it; else after the parent's rows so far.</summary>
    private int RowAfter(ITreeNode? sibling, ITreeNode? parent)
    {
        if (sibling is not null && _showing.ContainsKey(sibling))
            return BlockEnd(_rows.IndexOf(sibling));
        if (parent is null)
            return _rows.Count;
        var index = _rows.IndexOf(parent);
        return BlockEnd(index);
    }

    /// <summary>The index just past the row at <paramref name="index"/> and the rows under it.</summary>
    private int BlockEnd(int index)
    {
        var depth = DepthOf(_rows[index]);
        var end = index + 1;
        while (end < _rows.Count && DepthOf(_rows[end]) > depth)
            end++;
        return end;
    }

    private void RebuildAll()
    {
        foreach (var node in _rows)
            StopListening(node);
        _rows.Clear();
        _showing.Clear();
        var expanded = new List<ITreeNode>();
        if (_roots is not null)
            _rows.AddRange(Flatten(_roots, 0, null, expanded));
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        RaiseCountChanged();
        RaiseExpanded(expanded);
    }

    /// <summary>The rows for these nodes and, under each expanded one, its own; each is listened to from now on.</summary>
    private List<ITreeNode> Flatten(IList nodes, int depth, ITreeNode? parent, List<ITreeNode> expanded)
    {
        var rows = new List<ITreeNode>();
        Add(nodes, depth, parent);
        return rows;

        void Add(IList children, int level, ITreeNode? under)
        {
            foreach (var child in children.OfType<ITreeNode>())
            {
                if (!_showing.TryAdd(child, (level, under)))
                    continue;   // already in the tree somewhere: once only
                rows.Add(child);
                Listen(child);
                if (child.IsExpanded)
                {
                    expanded.Add(child);
                    Add(child.TreeChildren, level + 1, child);
                }
            }
        }
    }

    private void Insert(int index, List<ITreeNode> rows)
    {
        if (rows.Count == 0)
            return;
        _rows.InsertRange(index, rows);
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, rows, index));
        RaiseCountChanged();
    }

    private void RemoveRange(int index, int count)
    {
        if (count <= 0)
            return;
        var removed = _rows.GetRange(index, count);
        _rows.RemoveRange(index, count);
        foreach (var node in removed)
        {
            _showing.Remove(node);
            StopListening(node);
        }
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, index));
        RaiseCountChanged();
    }

    private void RaiseExpanded(List<ITreeNode> expanded)
    {
        foreach (var node in expanded)
            if (_showing.ContainsKey(node))
                Expanded?.Invoke(node);
    }

    private void RaiseCountChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    // ---------------------------------------------------------------- listening to showing nodes

    private readonly Dictionary<ITreeNode, NotifyCollectionChangedEventHandler> _childHandlers = new(ReferenceEqualityComparer.Instance);

    private void Listen(ITreeNode node)
    {
        node.PropertyChanged += OnNodePropertyChanged;
        if (node.TreeChildren is INotifyCollectionChanged children)
        {
            NotifyCollectionChangedEventHandler handler = (_, e) => OnNodeChildrenChanged(node, e);
            _childHandlers[node] = handler;
            children.CollectionChanged += handler;
        }
    }

    private void StopListening(ITreeNode node)
    {
        node.PropertyChanged -= OnNodePropertyChanged;
        if (_childHandlers.Remove(node, out var handler) && node.TreeChildren is INotifyCollectionChanged children)
            children.CollectionChanged -= handler;
    }

    // ---------------------------------------------------------------- the list (read-only)

    public int Count => _rows.Count;
    public ITreeNode this[int index] => _rows[index];
    object? IList.this[int index]
    {
        get => _rows[index];
        set => throw new NotSupportedException();
    }

    public IEnumerator<ITreeNode> GetEnumerator() => _rows.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => _rows.GetEnumerator();
    public int IndexOf(object? value) => value is ITreeNode node ? _rows.IndexOf(node) : -1;
    public bool Contains(object? value) => value is ITreeNode node && _showing.ContainsKey(node);
    public void CopyTo(Array array, int index) => ((ICollection)_rows).CopyTo(array, index);
    public bool IsReadOnly => true;
    public bool IsFixedSize => false;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}
