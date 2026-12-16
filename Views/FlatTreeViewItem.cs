using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AXamlIDE.Models;

namespace AXamlIDE.Views;

/// <summary>
/// A row of a <see cref="FlatTreeView"/>: a ListBoxItem (so selection, hover and focus look as in any list) indented
/// by its depth, with the expander arrow in front (theme: Styles/FlatTreeViewStyles.axaml). Its IsExpanded is the
/// node's: clicking the arrow, or double-clicking the row, opens or closes the node.
/// </summary>
public class FlatTreeViewItem : ListBoxItem
{
    /// <summary>The gap in front of every row's content for the arrow (as Fluent's TreeViewItem: 4 + 12 + 4); all of it clickable.</summary>
    private const double ChevronSpace = 20;

    public static readonly StyledProperty<int> LevelProperty =
        AvaloniaProperty.Register<FlatTreeViewItem, int>(nameof(Level));

    public static readonly StyledProperty<double> IndentProperty =
        AvaloniaProperty.Register<FlatTreeViewItem, double>(nameof(Indent), 16);

    public static readonly StyledProperty<bool> HasChildrenProperty =
        AvaloniaProperty.Register<FlatTreeViewItem, bool>(nameof(HasChildren));

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<FlatTreeViewItem, bool>(nameof(IsExpanded));

    public static readonly DirectProperty<FlatTreeViewItem, Thickness> RowPaddingProperty =
        AvaloniaProperty.RegisterDirect<FlatTreeViewItem, Thickness>(nameof(RowPadding), item => item.RowPadding);

    public static readonly DirectProperty<FlatTreeViewItem, Thickness> ChevronMarginProperty =
        AvaloniaProperty.RegisterDirect<FlatTreeViewItem, Thickness>(nameof(ChevronMargin), item => item.ChevronMargin);

    private Thickness _rowPadding;
    private Thickness _chevronMargin;
    private bool _showing;   // setting the row from its node: not a change to pass back

    public FlatTreeViewItem()
    {
        UpdateIndent();
        AddHandler(DoubleTappedEvent, OnDoubleTapped);
    }

    /// <summary>How deep the node is (0 for a root).</summary>
    public int Level
    {
        get => GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    /// <summary>How far each level is indented.</summary>
    public double Indent
    {
        get => GetValue(IndentProperty);
        set => SetValue(IndentProperty, value);
    }

    /// <summary>Whether the node has children (and so an arrow).</summary>
    public bool HasChildren
    {
        get => GetValue(HasChildrenProperty);
        set => SetValue(HasChildrenProperty, value);
    }

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    /// <summary>The content's padding: the item's own, plus the indent and the arrow's room.</summary>
    public Thickness RowPadding
    {
        get => _rowPadding;
        private set => SetAndRaise(RowPaddingProperty, ref _rowPadding, value);
    }

    /// <summary>Where the arrow sits: indented as the row is.</summary>
    public Thickness ChevronMargin
    {
        get => _chevronMargin;
        private set => SetAndRaise(ChevronMarginProperty, ref _chevronMargin, value);
    }

    /// <summary>Show a node's state (from <see cref="FlatTreeView"/>; not passed back to the node).</summary>
    internal void Show(int level, double indent, bool hasChildren, bool isExpanded)
    {
        _showing = true;
        try
        {
            Level = level;
            Indent = indent;
            HasChildren = hasChildren;
            IsExpanded = isExpanded;
        }
        finally
        {
            _showing = false;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LevelProperty || change.Property == IndentProperty || change.Property == PaddingProperty)
            UpdateIndent();
        else if (change.Property == IsExpandedProperty && !_showing && DataContext is ITreeNode node && node.IsExpanded != IsExpanded)
            node.IsExpanded = IsExpanded;   // the arrow or a double click: the rows follow the node
    }

    private void UpdateIndent()
    {
        var indent = 1 + Level * Indent;   // 1: as Fluent's TreeViewItem, whose header sits inside a 1 px border
        RowPadding = new Thickness(Padding.Left + indent + ChevronSpace, Padding.Top, Padding.Right, Padding.Bottom);
        ChevronMargin = new Thickness(indent, 0, 0, 0);   // the arrow's click area fills the ChevronSpace gap
    }

    // As a TreeViewItem: a double click on a row with children opens or closes it (not on the arrow, which already did).
    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (!HasChildren || e.Handled || (e.Source as Visual)?.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null)
            return;
        if (DataContext is ITreeNode node && this.FindAncestorOfType<FlatTreeView>()?.ExpandsOnDoubleClick is { } expands && !expands(node))
            return;
        IsExpanded = !IsExpanded;
        e.Handled = true;
    }
}
