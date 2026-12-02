using System;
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

    private PointerPressedEventArgs? _dragStart;   // a left press on a node, until it becomes a drag or is let go
    private ProjectTreeNode? _dragNode;
    private bool _droppedHere;                     // the node being dragged was dropped in the tree (not in another app)
    private TreeViewItem? _dropTarget;             // the row highlighted as the drop target

    // A slow second click on the name of the selected node renames it (as file managers do): a single click on it
    // starts this timer, and a double click (open) or a drag stops it.
    private readonly Avalonia.Threading.DispatcherTimer _slowClickTimer = new();
    private ProjectTreeNode? _slowClickNode;   // pressed on its name while already selected, until let go

    public ExplorerView()
    {
        InitializeComponent();

        // TreeViewItem.Expanded bubbles, so one handler on the TreeView catches every node.
        FileTree.AddHandler(TreeViewItem.ExpandedEvent, OnNodeExpanded, RoutingStrategies.Bubble);
        FileTree.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        FileTree.AddHandler(DoubleTappedEvent, OnDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        FileTree.AddHandler(KeyDownEvent, OnTreeKeyDown, RoutingStrategies.Bubble);
        FileTree.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
        FileTree.AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel);
        FileTree.AddHandler(KeyDownEvent, OnRenameKeyDown, RoutingStrategies.Tunnel);
        FileTree.AddHandler(LostFocusEvent, OnRenameLostFocus, RoutingStrategies.Bubble);
        _slowClickTimer.Tick += OnSlowClick;
        DragDrop.SetAllowDrop(FileTree, true);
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
            if (ReferenceEquals(ViewModel?.Workspace.SelectedNode, node) && FileTree.TreeContainerFromItem(node) is Control row)
                row.BringIntoView();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    // Children are loaded the first time a node is expanded.
    private async void OnNodeExpanded(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TreeViewItem { DataContext: ProjectTreeNode { NeedsPopulating: true } node })
            await node.PopulateAsync();
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        StopSlowClick();
        if (e.Source is Visual source && source.FindAncestorOfType<TextBox>(includeSelf: true) is not null)
            return;   // selecting a word in the rename box
        var item = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<TreeViewItem>().FirstOrDefault();
        var node = item?.DataContext as ProjectTreeNode ?? FileTree.SelectedItem as ProjectTreeNode;
        if (node is not { Kind: NodeKind.File } || string.IsNullOrEmpty(node.FullPath))
            return;

        e.Handled = true;
        if (node.Children.Count > 0 && item is not null)
        {
            item.IsExpanded = true;
            node.IsExpanded = true;
        }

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
            _dragNode = ItemAt(e.Source)?.DataContext as ProjectTreeNode;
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

        var control = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<TreeViewItem>().FirstOrDefault();
        _menuNode = control?.DataContext as ProjectTreeNode;
        control?.IsSelected = true;
    }

    private static bool IsOnName(object? source)
        => (source as Visual)?.GetSelfAndVisualAncestors().OfType<TextBlock>().Any(text => text.Classes.Contains("nodeName")) == true;

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragStart = null;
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
            if (!node.IsRenaming || FileTree.TreeContainerFromItem(node) is not TreeViewItem row)
                return;
            row.BringIntoView();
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
        var row = FileTree.TreeContainerFromItem(node) as TreeViewItem;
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

    private static TreeViewItem? ItemAt(object? source)
    => (source as Visual)?.GetSelfAndVisualAncestors().OfType<TreeViewItem>().FirstOrDefault();

    private async void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start || _dragNode is not { } node)
            return;
        var moved = e.GetPosition(FileTree) - start.GetPosition(FileTree);
        if (Math.Abs(moved.X) < 4 && Math.Abs(moved.Y) < 4)
            return;   // still a click
        _dragStart = null;
        StopSlowClick();

        // Inside the tree it moves the node; it also carries the file itself, so it can be dropped in another app
        // (the file manager, a browser upload, a chat window).
        var item = new DataTransferItem();
        item.Set(NodeFormat, node);
        if (await StorageItemFor(node.FullPath) is { } file)
            item.SetFile(file);
        var transfer = new DataTransfer();
        transfer.Add(item);
        _droppedHere = false;
        var result = await DragDrop.DoDragDropAsync(start, transfer, DragDropEffects.Move | DragDropEffects.Copy);   // returns when it's dropped
        _dragNode = null;
        if (!_droppedHere && result.HasFlag(DragDropEffects.Move) && ViewModel is { } vm)
            await vm.DraggedOutAsync(node);   // another app moved it out
    }

    private async Task<Avalonia.Platform.Storage.IStorageItem?> StorageItemFor(string path)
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
            var ok = _dragNode is { } dragged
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
    private ProjectTreeNode? DropTargetNode(TreeViewItem? item)
        => item?.DataContext as ProjectTreeNode ?? ViewModel?.Workspace.Roots.FirstOrDefault();

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        ShowDropTarget(null);
        if (ViewModel is not { } vm)
            return;
        if (e.DataTransfer.Contains(NodeFormat))
        {
            _droppedHere = true;
            if (_dragNode is { } dragged && ItemAt(e.Source)?.DataContext is ProjectTreeNode target)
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

    private void ShowDropTarget(TreeViewItem? item)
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
        if (ViewModel is not { } vm || FileTree.SelectedItem is not ProjectTreeNode node || e.Source is TextBox)
            return;   // typing in the rename box: Delete and Ctrl+C are for its text

        ICommand? command = (e.Key, e.KeyModifiers) switch
        {
            (Key.F2, KeyModifiers.None) => vm.RenameCommand,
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
