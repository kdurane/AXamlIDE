using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using AXamlIDE.Models;
using AXamlIDE.ViewModels;

// ReSharper disable AsyncVoidEventHandlerMethod

namespace AXamlIDE.Views;

/// <summary>The Explorer panel (workspace tree). DataContext: <see cref="ExplorerViewModel"/>.</summary>
public partial class ExplorerView : UserControl
{
    // The dragged node travels inside the app as the object itself (not as text).
    private static readonly DataFormat<ProjectTreeNode> NodeFormat =
        DataFormat.CreateInProcessFormat<ProjectTreeNode>("AXamlIDE.ExplorerNode");

    // Dragging a node. Inside the window the tree runs the drag itself (pointer captured, its own cursor and drop
    // highlight); only when the pointer leaves the window does it become a system drag, carrying the file to another
    // app. Not a system drag throughout: on Linux under Wayland the compositor draws the cursor of a system drag, and
    // over our own (XWayland) window it showed "no drop" even where the drop worked.
    private PointerPressedEventArgs? _dragStart;   // a left press on a node, until it becomes a drag or is let go
    private PointerPressedEventArgs? _pressed;     // that press, kept for the system drag (it needs the press event)
    private ProjectTreeNode? _dragNode;                          // the row pressed (shown by the drag image)
    private IReadOnlyList<ProjectTreeNode> _dragNodes = [];      // what the drag carries: the selection, when the press was on it
    private ProjectTreeNode? _narrowSelectionTo;                 // a plain click on one of several selected rows: select just it on release
    private bool _treeDragging;                    // the tree's own drag is under way
    private bool _droppedHere;                     // the node being dragged was dropped in the tree (not in another app)
    private FlatTreeViewItem? _dropTarget;             // the row highlighted as the drop target
    private static readonly Cursor MoveCursor = new(StandardCursorType.DragMove);

    // A slow second click on the name of the selected node renames it (as file managers do): a single click on it
    // starts this timer, and a double click (open) or a drag stops it.
    private readonly Avalonia.Threading.DispatcherTimer _slowClickTimer = new();
    private ProjectTreeNode? _slowClickNode;   // pressed on its name while already selected, until let go

    public ExplorerView()
    {
        InitializeComponent();

        FileTree.NodeExpanded += OnNodeExpanded;
        FileTree.ExpandsOnDoubleClick = node => node is not ProjectTreeNode { Kind: NodeKind.File };   // a file opens, its nested files stay as they are
        FileTree.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        FileTree.AddHandler(DoubleTappedEvent, OnDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        FileTree.AddHandler(KeyDownEvent, OnTreeKeyDown, RoutingStrategies.Bubble);
        // handledEventsToo: in the main window the dock around the panel can mark pointer moves handled first, and
        // then the drag never saw the pointer move (only the release).
        FileTree.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        FileTree.AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        FileTree.AddHandler(PointerCaptureLostEvent, (_, _) => EndTreeDrag(), RoutingStrategies.Bubble);
        FileTree.AddHandler(KeyDownEvent, OnRenameKeyDown, RoutingStrategies.Tunnel);
        FileTree.AddHandler(LostFocusEvent, OnRenameLostFocus, RoutingStrategies.Bubble);
        _slowClickTimer.Tick += OnSlowClick;
        DragDrop.SetAllowDrop(FileTree, true);
        // Enter too: Avalonia raises DragEnter (not DragOver) each time the pointer crosses onto another element, e.g.
        // from a row's icon to its name, and an unanswered one lets anything drop, so the cursor kept changing.
        FileTree.AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        FileTree.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        FileTree.AddHandler(DragDrop.DragLeaveEvent, (_, _) => ShowDropTarget(null));
        FileTree.AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private ExplorerViewModel? ViewModel => DataContext as ExplorerViewModel;

    // The tree follows the active document (ExplorerViewModel.TrackActiveAsync): scroll the selected row into view.
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (ViewModel is { } vm)
        {
            vm.Workspace.PropertyChanged += OnWorkspacePropertyChanged;
            vm.RenameStarted += OnRenameStarted;
        }
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WorkspaceViewModel.SelectedNode) || ViewModel?.Workspace.SelectedNode is not { } node)
            return;
        // The row may not exist yet (folders just expanded): look once the tree has laid out.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(ViewModel?.Workspace.SelectedNode, node))
                FileTree.ScrollIntoView(node);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    // Children are loaded the first time a node is shown expanded.
    private async void OnNodeExpanded(object? sender, ITreeNode expanded)
    {
        if (expanded is ProjectTreeNode { NeedsPopulating: true } node)
            await node.PopulateAsync();
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        StopSlowClick();
        if (e.Source is Visual source && source.FindAncestorOfType<TextBox>(includeSelf: true) is not null)
            return;   // selecting a word in the rename box
        var item = ItemAt(e.Source);
        var node = item?.DataContext as ProjectTreeNode ?? FileTree.SelectedItem as ProjectTreeNode;
        if (node is not { Kind: NodeKind.File } || string.IsNullOrEmpty(node.FullPath))
            return;

        e.Handled = true;
        ViewModel?.OpenFileCommand.Execute(node);
    }

    // Right-click selects the node under the pointer; the menu (ExplorerView.axaml) then opens for it.
    private ProjectTreeNode? _menuNode;

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<TextBox>(includeSelf: true) is not null)
            return;   // in the rename box: selecting its text, not dragging the node

        if (e.GetCurrentPoint(FileTree).Properties.IsLeftButtonPressed)
        {
            _dragStart = e;
            _pressed = e;
            _dragNode = ItemAt(e.Source)?.DataContext as ProjectTreeNode;
            _narrowSelectionTo = null;
            var selected = FileTree.SelectedItems?.OfType<ProjectTreeNode>().ToList() ?? [];
            var onSelection = _dragNode is not null && selected.Count > 1 && selected.Contains(_dragNode);
            _dragNodes = onSelection ? selected : _dragNode is null ? [] : [_dragNode];
            if (onSelection && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) == 0)
            {
                // Pressing one of several selected rows keeps them all selected, so they can be dragged together
                // (VS, VS Code); let go without dragging and it's an ordinary click selecting just that row.
                e.Handled = true;
                _narrowSelectionTo = _dragNode;
                FileTree.Focus();
            }
            StopSlowClick();
            // Already selected (before this press), on its name, the tree already had focus, and a single click.
            if (e.ClickCount == 1
                && _dragNode is { IsRenaming: false } node
                && ReferenceEquals(node, FileTree.SelectedItem)
                && FileTree.IsKeyboardFocusWithin
                && IsOnName(e.Source)
                && ViewModel?.CanChange(node) == true)
                _slowClickNode = node;
            return;
        }

        if (!e.GetCurrentPoint(FileTree).Properties.IsRightButtonPressed)
            return;

        _menuNode = ItemAt(e.Source)?.DataContext as ProjectTreeNode;
        // As VS: a right-click inside the selection keeps it; on another row, that row alone is selected.
        if (_menuNode is not null && FileTree.SelectedItems?.Contains(_menuNode) != true)
            FileTree.SelectedItem = _menuNode;
    }

    private static bool IsOnName(object? source)
        => (source as Visual)?.GetSelfAndVisualAncestors().OfType<TextBlock>().Any(text => text.Classes.Contains("nodeName")) == true;

    private async void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragStart = null;
        var narrowTo = _narrowSelectionTo;
        _narrowSelectionTo = null;
        if (_treeDragging)
        {
            e.Handled = true;
            var (dragged, target) = (_dragNodes, TreeDragTarget(e).Target);
            EndTreeDrag();
            e.Pointer.Capture(null);
            if (target is not null && ViewModel is { } vm && vm.CanDrop(dragged, target))
                await vm.DropAsync(dragged, target);
            return;
        }
        if (narrowTo is not null)
        {
            FileTree.SelectedItems?.Clear();
            FileTree.SelectedItem = narrowTo;
        }
        if (_slowClickNode is null)
            return;
        // Wait out the double-click time: a second click in it is a double click (open), not a rename.
        var doubleClickTime = Application.Current?.PlatformSettings?.GetDoubleTapTime(e.Pointer.Type) ?? TimeSpan.FromMilliseconds(500);
        _slowClickTimer.Interval = doubleClickTime + TimeSpan.FromMilliseconds(50);
        _slowClickTimer.Start();
    }

    private void OnSlowClick(object? sender, EventArgs e)
    {
        var node = _slowClickNode;
        StopSlowClick();
        if (node is not null && ReferenceEquals(node, FileTree.SelectedItem))
            ViewModel?.RenameCommand.Execute(node);
    }

    private void StopSlowClick()
    {
        _slowClickTimer.Stop();
        _slowClickNode = null;
    }

    // ------------------------------------------------------------- inline rename

    // The view model has set node.IsRenaming: once the row shows its text box, fill it and select the name
    // without its extension (Foo of Foo.cs, MainWindow of MainWindow.axaml.cs), as file managers do.
    private void OnRenameStarted(ProjectTreeNode node)
        => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!node.IsRenaming)
                return;
            FileTree.ScrollIntoView(node);
            if (FileTree.ContainerFromItem(node) is not FlatTreeViewItem row)
                return;
            var box = row.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(text => text.Classes.Contains("rename")
                && ReferenceEquals(text.DataContext, node));
            if (box is null)
                return;
            box.Text = node.Name;
            box.Focus();
            box.SelectionStart = 0;
            box.SelectionEnd = node.Kind == NodeKind.File ? NameWithoutExtension(node.Name).Length : node.Name.Length;
        }, Avalonia.Threading.DispatcherPriority.Loaded);

    private static string NameWithoutExtension(string name)
    {
        if (name.EndsWith(".axaml.cs", StringComparison.OrdinalIgnoreCase) && name.Length > ".axaml.cs".Length)
            return name[..^".axaml.cs".Length];
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;   // .gitignore: all of it
    }

    private static ProjectTreeNode? RenamingNode(object? source)
        => source is TextBox { DataContext: ProjectTreeNode { IsRenaming: true } node } box && box.Classes.Contains("rename") ? node : null;

    // Enter renames, Esc cancels; both give the focus back to the row.
    private async void OnRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (RenamingNode(e.Source) is not { } node || ViewModel is not { } vm || e.Source is not TextBox box)
            return;
        if (e.Key is not (Key.Enter or Key.Escape))
            return;
        e.Handled = true;
        var row = FileTree.ContainerFromItem(node) as FlatTreeViewItem;
        if (e.Key == Key.Escape)
            vm.CancelRename(node);
        row?.Focus();
        if (e.Key == Key.Enter)
            await vm.CommitRenameAsync(node, box.Text ?? "");
    }

    // Clicking away renames, as in VS Code.
    private async void OnRenameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (RenamingNode(e.Source) is { } node && ViewModel is { } vm && e.Source is TextBox box)
            await vm.CommitRenameAsync(node, box.Text ?? "");
    }

    private static FlatTreeViewItem? ItemAt(object? source)
        => (source as Visual)?.GetSelfAndVisualAncestors().OfType<FlatTreeViewItem>().FirstOrDefault();

    private async void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_treeDragging)
        {
            if (!e.GetCurrentPoint(FileTree).Properties.IsLeftButtonPressed)
            {
                EndTreeDrag();   // let go somewhere the tree missed the release
                e.Pointer.Capture(null);
                return;
            }
            if (_dragNodes.Count > 0 && _pressed is { } pressed && IsOutsideWindow(e))
            {
                // Off the window: carry on as a system drag, so another app can take the files.
                EndTreeDrag();
                e.Pointer.Capture(null);
                await SystemDragAsync(pressed, _dragNodes);
            }
            else
                ShowTreeDrag(e);
            return;
        }

        if (_dragStart is not { } start || _dragNode is null)
            return;
        if (!e.GetCurrentPoint(FileTree).Properties.IsLeftButtonPressed)
        {
            // The press was let go where the tree didn't see it: a dialog opened in between (renaming a file asks
            // about its class when the click away commits the rename). Not a drag.
            _dragStart = null;
            _narrowSelectionTo = null;
            return;
        }
        var moved = e.GetPosition(FileTree) - start.GetPosition(FileTree);
        if (Math.Abs(moved.X) < 4 && Math.Abs(moved.Y) < 4)
            return;   // still a click
        _dragStart = null;
        _narrowSelectionTo = null;
        StopSlowClick();
        _treeDragging = true;
        e.Pointer.Capture(FileTree);
        ShowTreeDrag(e);
    }

    /// <summary>
    /// The row under the pointer (<paramref name="hovered"/>, any row), and the row and node the dragged node would
    /// drop into, when it can be dropped there.
    /// </summary>
    private (FlatTreeViewItem? Row, ProjectTreeNode? Target) TreeDragTarget(PointerEventArgs e) => TreeDragTarget(e, out _);

    private (FlatTreeViewItem? Row, ProjectTreeNode? Target) TreeDragTarget(PointerEventArgs e, out FlatTreeViewItem? hovered)
    {
        hovered = null;
        if (TopLevel.GetTopLevel(this) is not { } top || _dragNodes is not { Count: > 0 } dragged || ViewModel is not { } vm)
            return default;
        if (top.InputHitTest(e.GetPosition(top)) is not Visual hit || !hit.GetSelfAndVisualAncestors().Contains(FileTree))
            return default;   // not over the tree
        var row = hovered = ItemAt(hit);
        return row?.DataContext is ProjectTreeNode target && vm.CanDrop(dragged, target) ? (row, target) : default;
    }

    // A closed folder the drag rests on opens after a moment (VS Code), so a file can go deeper in one drag.
    private static readonly TimeSpan OpenFolderDelay = TimeSpan.FromMilliseconds(500);
    private Avalonia.Threading.DispatcherTimer? _openFolderTimer;
    private ProjectTreeNode? _openFolderNode;

    private void OpenFolderAfterAWhile(FlatTreeViewItem? row)
    {
        var node = row?.DataContext as ProjectTreeNode;
        if (ReferenceEquals(node, _openFolderNode))
            return;   // still on the same row: its timer keeps running
        _openFolderTimer?.Stop();
        _openFolderNode = node is { IsExpanded: false, Children.Count: > 0 } ? node : null;
        if (_openFolderNode is null)
            return;
        _openFolderTimer ??= new Avalonia.Threading.DispatcherTimer { Interval = OpenFolderDelay };
        _openFolderTimer.Tick -= OnOpenFolderTimer;
        _openFolderTimer.Tick += OnOpenFolderTimer;
        _openFolderTimer.Start();
    }

    private void OnOpenFolderTimer(object? sender, EventArgs e)
    {
        _openFolderTimer?.Stop();
        if (_treeDragging && _openFolderNode is { } node)
            node.IsExpanded = true;   // loads its children (OnNodeExpanded) the first time
    }

    // The closed hand and the row highlighted where it can go; the usual arrow and no highlight where it can't.
    private void ShowTreeDrag(PointerEventArgs e)
    {
        var (row, _) = TreeDragTarget(e, out var hovered);
        OpenFolderAfterAWhile(hovered);
        ShowDropTarget(row);
        FileTree.Cursor = row is null ? null : MoveCursor;
        // The drag image, just below and right of the pointer (VS Code's).
        var at = e.GetPosition(DragLayer);
        DragGhost.DataContext = _dragNode;
        DragGhostMore.Text = _dragNodes.Count > 1 ? $"+{_dragNodes.Count - 1}" : "";
        Canvas.SetLeft(DragGhost, at.X + 14);
        Canvas.SetTop(DragGhost, at.Y + 10);
        DragGhost.IsVisible = true;
        ScrollNearEdge(e);
    }

    /// <summary>Scroll the tree while the drag is near its top or bottom edge, so a far folder can be reached.</summary>
    private void ScrollNearEdge(PointerEventArgs e)
    {
        if (FileTree.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroller)
            return;
        var y = e.GetPosition(FileTree).Y;
        const double edge = 24;
        var step = y < edge ? -12 : y > FileTree.Bounds.Height - edge ? 12 : 0;
        if (step != 0)
            scroller.Offset = scroller.Offset.WithY(Math.Clamp(scroller.Offset.Y + step, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height)));
    }

    private bool IsOutsideWindow(PointerEventArgs e)
        => TopLevel.GetTopLevel(this) is { } top && !new Rect(top.Bounds.Size).Contains(e.GetPosition(top));

    private void EndTreeDrag()
    {
        if (!_treeDragging)
            return;
        _treeDragging = false;
        _openFolderTimer?.Stop();
        _openFolderNode = null;
        ShowDropTarget(null);
        FileTree.Cursor = null;
        DragGhost.IsVisible = false;
    }

    /// <summary>
    /// The drag as a system one (the pointer left the window): it carries the files themselves, so another app can take
    /// them (the file manager, a browser upload, a chat window), and still the nodes, should they come back to the tree.
    /// </summary>
    private async Task SystemDragAsync(PointerPressedEventArgs start, IReadOnlyList<ProjectTreeNode> nodes)
    {
        var transfer = new DataTransfer();
        foreach (var node in nodes)
        {
            var item = new DataTransferItem();
            item.Set(NodeFormat, node);
            if (await StorageItemFor(node.FullPath) is { } file)
                item.SetFile(file);
            transfer.Add(item);
        }
        _droppedHere = false;
        var result = await DragDrop.DoDragDropAsync(start, transfer, DragDropEffects.Move | DragDropEffects.Copy);   // returns when it's dropped
        _dragNode = null;
        _dragNodes = [];
        if (!_droppedHere && result.HasFlag(DragDropEffects.Move) && ViewModel is { } vm)
            foreach (var node in nodes)
                await vm.DraggedOutAsync(node);   // another app moved it out
    }

    private async Task<IStorageItem?> StorageItemFor(string path)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage || path.Length == 0)
            return null;
        try
        {
            if (File.Exists(path))
                return await storage.TryGetFileFromPathAsync(path);
            if (Directory.Exists(path))
                return await storage.TryGetFolderFromPathAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        return null;

    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        // While dragging, Linux only says what kind of data it is (the data itself arrives on drop),
        // so check the kind, and use the node this view started dragging.
        var item = ItemAt(e.Source);
        if (e.DataTransfer.Contains(NodeFormat))
        {
            var ok = _dragNodes is { Count: > 0 } dragged
                     && item?.DataContext is ProjectTreeNode target
                     && ViewModel?.CanDrop(dragged, target) == true;
            e.DragEffects = ok ? DragDropEffects.Move : DragDropEffects.None;   // the cursor shows which
            ShowDropTarget(ok ? item : null);
            return;
        }

        // Files from another app (the file manager): copied into the folder under the pointer, or the workspace's.
        var canCopy = e.DataTransfer.Contains(DataFormat.File)
                      && DropTargetNode(item) is { } folderNode
                      && ViewModel?.CanDropFiles(folderNode) == true;
        e.DragEffects = canCopy ? DragDropEffects.Copy : DragDropEffects.None;
        ShowDropTarget(canCopy ? item : null);
    }

    /// <summary>The node files are dropped on: the row under the pointer, or the workspace root below the last row.</summary>
    private ProjectTreeNode? DropTargetNode(FlatTreeViewItem? item)
        => item?.DataContext as ProjectTreeNode ?? ViewModel?.Workspace.Roots.FirstOrDefault();

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        ShowDropTarget(null);
        if (ViewModel is not { } vm)
            return;
        if (e.DataTransfer.Contains(NodeFormat))
        {
            _droppedHere = true;
            if (_dragNodes is { Count: > 0 } dragged && ItemAt(e.Source)?.DataContext is ProjectTreeNode target)
                await vm.DropAsync(dragged, target);
            return;
        }

        if (DropTargetNode(ItemAt(e.Source)) is { } folderNode
            && e.DataTransfer.TryGetFiles() is { Length: > 0 } files)
        {
            var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToList();
            if (paths.Count > 0)
                await vm.DropFilesAsync(paths, folderNode);
        }
    }

    private void ShowDropTarget(FlatTreeViewItem? item)
    {
        _dropTarget?.Classes.Remove("dropTarget");
        _dropTarget = item;
        _dropTarget?.Classes.Add("dropTarget");
    }


    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is not ContextMenu menu || ViewModel is not { } vm || _menuNode is not { } node)
        {
            e.Cancel = true;   // not over a node
            return;
        }
        menu.DataContext = new ExplorerNodeMenu(node, vm);
        _menuNode = null;
    }

    private async void OnCopyPathClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: ExplorerNodeMenu { Node: var node } })
            await CopyPathAsync(node);
    }

    // F2, Delete and Ctrl+X/C/V act on the selected node while the tree has focus.
    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (_treeDragging && e.Key == Key.Escape)
        {
            EndTreeDrag();
            e.Handled = true;
            return;
        }
        if (ViewModel is not { } vm || FileTree.SelectedItem is not ProjectTreeNode node || e.Source is TextBox)
            return;   // typing in the rename box: Delete and Ctrl+C are for its text

        ICommand? command = (e.Key, e.KeyModifiers) switch
        {
            (Key.F2, KeyModifiers.None) => vm.RenameCommand,
            (Key.Delete, KeyModifiers.None) when vm.Workspace.IsSolutionProject(node) => vm.RemoveProjectCommand,   // VS: Remove
            (Key.Delete, KeyModifiers.None) => vm.DeleteCommand,
            (Key.X, KeyModifiers.Control) => vm.CutCommand,
            (Key.C, KeyModifiers.Control) => vm.CopyCommand,
            (Key.V, KeyModifiers.Control) => vm.PasteCommand,
            _ => null
        };
        if (command?.CanExecute(node) != true)
            return;
        command.Execute(node);
        e.Handled = true;
    }

    // Uses the clipboard of whichever window this panel is in.
    private async Task CopyPathAsync(ProjectTreeNode node)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                            ?? throw new InvalidOperationException("The clipboard is unavailable.");
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.CreateText(node.FullPath));
            await clipboard.SetDataAsync(transfer);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            ViewModel?.Status($"Couldn't copy path: {ex.Message}");
        }
    }
}
