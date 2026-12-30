using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Models;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Search;
using AXamlIDE.Services.Workspace;
using CommunityToolkit.Mvvm.Input;

namespace AXamlIDE.ViewModels;

/// <summary>
/// The explorer's file operations (right-click menu, and F2 / Delete / Ctrl+X/C/V in the tree): add a new item or
/// folder, cut, copy, paste, rename, delete to the trash. The work on disk is <see cref="FileOperations"/>; this keeps open documents and
/// the tree in step. A renamed or moved file that's open is closed and reopened at its new path (with its unsaved
/// changes); a deleted one is closed.
/// </summary>
public sealed partial class ExplorerViewModel
{
    /// <summary>What Cut/Copy put aside for Paste (the explorer's own clipboard: paths, not file contents).</summary>
    private (string Path, bool IsCut)? _clipboard;

    /// <summary>Files and folders can be cut, copied, renamed and deleted; the workspace root, solutions and projects can't.</summary>
    public bool CanChange(ProjectTreeNode? node)
        => node is { Kind: NodeKind.File or NodeKind.Directory or NodeKind.Folder, FullPath.Length: > 0 }
           && !Workspace.Roots.Contains(node);

    public bool HasClipboard => _clipboard is not null;

    /// <summary>
    /// Add > New Item... (Ctrl+Shift+A): Add New Item into the node's folder (the selection's when
    /// there's no node, from a key or the File menu), then open what it made.
    /// </summary>
    [RelayCommand]
    private Task NewItem(ProjectTreeNode? node) => AddItemAsync(node, null);

    /// <summary>Add > Class... (Shift+Alt+C): Add New Item on the Class template.</summary>
    [RelayCommand]
    private Task NewClass(ProjectTreeNode? node) => AddItemAsync(node, "Class");

    private async Task AddItemAsync(ProjectTreeNode? node, string? templateName)
    {
        if (TargetFolder(node) is not var (folderNode, folder))
        {
            Status("Open a folder or solution first.");
            return;
        }
        if (await _dialogs.AddNewItemAsync(folder, Workspace.Roots.FirstOrDefault()?.FullPath is { } root ? FolderOf(root) : null, templateName)
            is not [var main, ..] files)
            return;

        try
        {
            await ItemTemplates.WriteAsync(files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status($"Couldn't add '{Path.GetFileName(main.Path)}': {ex.Message}");
            return;
        }

        await ReloadAsync(folderNode, select: main.Path);
        _documents.OpenAndActivate(main.Path);
        Status(files.Count == 1 ? $"Added {Path.GetFileName(main.Path)}." : $"Added {string.Join(", ", files.Select(file => Path.GetFileName(file.Path)))}.");
    }

    /// <summary>Add > New Folder... (Shift+Alt+N).</summary>
    [RelayCommand]
    private async Task NewFolder(ProjectTreeNode? node)
    {
        if (TargetFolder(node) is not var (folderNode, folder))
        {
            Status("Open a folder or solution first.");
            return;
        }
        if (await _dialogs.PromptForTextAsync("New Folder", "Folder name", "Add", "NewFolder") is not { } name || name.Trim().Length == 0)
            return;
        name = name.Trim();
        if (FileOperations.InvalidNameReason(name) is { } reason)
        {
            Status(reason);
            return;
        }
        var path = Path.Combine(folder, name);
        if (Directory.Exists(path) || File.Exists(path))
        {
            Status($"'{name}' already exists here.");
            return;
        }

        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status($"Couldn't add the folder '{name}': {ex.Message}");
            return;
        }
        await ReloadAsync(folderNode, select: path);
    }

    /// <summary>Where a new item goes: the node's folder; with no node, the selection's, else the workspace root's.</summary>
    private (ProjectTreeNode Node, string Folder)? TargetFolder(ProjectTreeNode? node)
    {
        node ??= Workspace.SelectedNode ?? Workspace.Roots.FirstOrDefault();
        return node is not null && FolderFor(node) is { } folder ? (node, folder) : null;
    }

    /// <summary>A root's folder: itself, or the folder its .sln / .csproj is in.</summary>
    private static string FolderOf(string path) => Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;

    [RelayCommand]
    private void Cut(ProjectTreeNode? node) => PutAside(node, isCut: true);

    [RelayCommand]
    private void Copy(ProjectTreeNode? node) => PutAside(node, isCut: false);

    private void PutAside(ProjectTreeNode? node, bool isCut)
    {
        if (!CanChange(node))
            return;
        _clipboard = (node!.FullPath, isCut);
        PasteCommand.NotifyCanExecuteChanged();
        Status($"{(isCut ? "Cut" : "Copied")} '{node.Name}': paste it into a folder.");
    }

    /// <summary>Paste into the node if it's a folder, else into the folder the node is in.</summary>
    [RelayCommand(CanExecute = nameof(HasClipboard))]
    private async Task Paste(ProjectTreeNode? node)
    {
        if (_clipboard is not var (source, isCut) || node is null || FolderFor(node) is not { } folder)
            return;

        if (isCut)
        {
            if (await MoveWithNamespacesAsync(source, node, folder, alwaysAsk: false) is null)
                return;
            _clipboard = null;
            PasteCommand.NotifyCanExecuteChanged();
            return;
        }

        string pasted;
        try
        {
            pasted = await Task.Run(() => FileOperations.Paste(source, folder, move: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status($"Couldn't paste: {ex.Message}");
            return;
        }
        await ReloadAsync(node, select: pasted);

    }

    /// <summary>
    /// Move a file or folder into a folder, keeping its open tabs open. Returns the new path, or null. With
    /// <paramref name="reload"/> false the tree is left as it was, for a batch that reloads once at the end.
    /// </summary>
    private async Task<string?> MoveAsync(string source, ProjectTreeNode targetNode, string folder, bool reload = true)
    {
        var reopen = ReleaseOpenDocuments(source);

        string moved;
        try
        {
            moved = await Task.Run(() => FileOperations.Paste(source, folder, move: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Reopen(reopen, source, source);
            Status($"Couldn't move: {ex.Message}");
            return null;
        }

        Reopen(reopen, source, moved);
        await UpdateProjectPathsAsync(source, moved);
        if (reload)
        {
            await ReloadAsync(FindNode(source) ?? targetNode);
            await ReloadAsync(targetNode, select: moved);
        }
        return moved;
    }

    /// <summary>Whether a dragged node can be dropped on target (a folder, or a file meaning its folder).</summary>
    public bool CanDrop(ProjectTreeNode dragged, ProjectTreeNode target)
        => CanChange(dragged)
           && FolderFor(target) is { } folder
           && !FileOperations.IsSameOrInside(folder, dragged.FullPath)                          // not into itself
           && Path.GetDirectoryName(dragged.FullPath) != Path.TrimEndingDirectorySeparator(folder); // not where it is

    /// <summary>Whether any of the dragged nodes can be dropped on target (those that can't stay where they are).</summary>
    public bool CanDrop(IReadOnlyList<ProjectTreeNode> dragged, ProjectTreeNode target)
        => dragged.Any(node => CanDrop(node, target));

    /// <summary>A node dropped on another in the explorer: ask, then move it.</summary>
    public Task DropAsync(ProjectTreeNode dragged, ProjectTreeNode target) => DropAsync([dragged], target);

    /// <summary>
    /// Nodes (the explorer's selection) dropped on another: ask once, then move each that can go there. A node inside
    /// another dragged folder goes with that folder, and a code-behind goes with its .axaml, never alone.
    /// </summary>
    public async Task DropAsync(IReadOnlyList<ProjectTreeNode> dragged, ProjectTreeNode target)
    {
        if (FolderFor(target) is not { } folder)
            return;
        var paths = dragged.Where(node => CanDrop(node, target)).Select(node => node.FullPath).ToList();
        var sources = paths
            .Select(path => path.EndsWith(".axaml.cs", StringComparison.OrdinalIgnoreCase) && File.Exists(path[..^3]) ? path[..^3] : path)
            .Distinct(StringComparer.Ordinal)
            .Where(path => !paths.Any(other => other != path && FileOperations.IsSameOrInside(path, other) && Directory.Exists(other)))
            .ToList();
        if (sources.Count > 0)
            await MoveWithNamespacesAsync(sources, target, folder, alwaysAsk: true);
    }

    private Task<string?> MoveWithNamespacesAsync(string source, ProjectTreeNode targetNode, string folder, bool alwaysAsk)
        => MoveWithNamespacesAsync([source], targetNode, folder, alwaysAsk);

    /// <summary>
    /// Move, with "update namespaces": ask (always for a drag; for Paste only when namespaces could change),
    /// with an "update namespaces and references" box (ticked) when they could. Then each item in turn: work out what
    /// its move changes in the code (NamespaceMove), move it, and update the code if wanted. One after another, so
    /// each plan sees the code as the moves before it left it. Returns the last new path, or null if nothing moved.
    /// </summary>
    private async Task<string?> MoveWithNamespacesAsync(List<string> sources, ProjectTreeNode targetNode, string folder, bool alwaysAsk)
    {
        var changesNamespaces = sources.Any(source => NamespaceMove.ChangesNamespace(source, folder));
        var choice = MoveChoice.Move;
        if (alwaysAsk || changesNamespaces)
        {
            var what = sources.Count == 1
                ? $"'{Path.GetFileName(sources[0])}'{(FileOperations.CodeBehindOf(sources[0]) is null ? "" : " and its code-behind")}"
                : $"{sources.Count} items";
            choice = await _dialogs.ConfirmMoveAsync($"Move {what} to '{Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))}'?", changesNamespaces);
            if (choice == MoveChoice.Cancel)
                return null;
        }

        var root = Workspace.Roots.FirstOrDefault()?.FullPath is { } workspace ? FolderOf(workspace) : folder;
        IReadOnlyList<string> searchRoots = _model.SearchRoots is { Count: > 0 } roots ? roots : [root];
        string? last = null;
        var (updated, failed) = (0, 0);
        var skipped = new List<string>();
        var movedFrom = new List<string>();
        using (Workspace.HoldDiskChanges())   // the tree is reloaded once below, not per file
        {
            foreach (var source in sources)
            {
                IReadOnlyList<NamespaceFileUpdate> updates = [];
                if (choice == MoveChoice.MoveAndUpdateNamespaces)
                {
                    var openTexts = _openDocuments.Documents.ToDictionary(
                        document => Path.GetFullPath(document.Path), document => document.Document.Text, StringComparer.Ordinal);
                    try
                    {
                        updates = await Task.Run(() => NamespaceMove.Plan(source, folder, searchRoots, openTexts));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // still move it
                    }
                }
                if (await MoveAsync(source, targetNode, folder, reload: false) is not { } moved)
                    continue;
                movedFrom.Add(source);
                last = moved;
                var (replaced, changedMeanwhile) = ApplyNamespaceUpdates(updates);
                updated += replaced;
                failed += changedMeanwhile;
                skipped.AddRange(updates.Where(update => update.UpdatedText == update.OriginalText).Select(update => Path.GetFileName(update.Path)));
            }

            // Each folder they left, once: after reloading one, the others moved out of it are no longer in the tree.
            var targetPath = targetNode.FullPath;
            foreach (var source in movedFrom)
            {
                if (FindNode(source) is { } node)
                    await ReloadAsync(node);
            }
            if (last is not null)
                await ReloadAsync(FindNode(targetPath) ?? targetNode, select: last);
        }

        if (last is not null && choice == MoveChoice.MoveAndUpdateNamespaces)
            Status($"Updated namespaces in {updated} file(s)"
                   + (failed > 0 ? $"; {failed} changed in the meantime and were left as they were" : "")
                   + (skipped.Count > 0 ? $"; left {string.Join(", ", skipped)} as it was (more than one namespace, or a partial class split across folders)" : "")
                   + ".");
        return last;
    }

    /// <summary>
    /// Write the namespace updates. The files on disk have already moved, so the project only builds again once the
    /// updates are saved too: closed files are written, and open ones are saved unless they already had unsaved
    /// edits of yours (those are changed and left for you to save). A file that changed since the plan was made is
    /// left alone.
    /// </summary>
    private (int Replaced, int Failed) ApplyNamespaceUpdates(IReadOnlyList<NamespaceFileUpdate> updates)
    {
        updates = [.. updates.Where(update => update.UpdatedText != update.OriginalText)];   // skipped files only have a note
        if (updates.Count == 0)
            return (0, 0);
        var paths = updates.Select(update => update.Path).ToHashSet(StringComparer.Ordinal);
        var cleanBefore = _openDocuments.Documents
            .Where(document => !document.IsDirty && !document.IsReadOnly && paths.Contains(Path.GetFullPath(document.Path)))
            .ToList();

        var plan = new WorkspaceReplacePlan(
            [.. updates.Select(update => new WorkspaceFileReplacement(update.Path, update.OriginalText, update.UpdatedText, update.Changes.Count))],
            updates.Sum(update => update.Changes.Count),
            LimitReached: false);
        var open = _openDocuments.Documents.ToDictionary(
            document => Path.GetFullPath(document.Path), document => (ITextBuffer)document, StringComparer.Ordinal);
        var summary = new WorkspaceSearchService().ApplyReplacePlan(plan, open);
        foreach (var document in cleanBefore.Where(document => document.IsDirty))
        {
            try
            {
                _openDocuments.Save(document);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status($"Couldn't save '{document.Title}': {ex.Message}");
            }
        }
        return (summary.ReplacedFiles, summary.FailedFiles);
    }


    /// <summary>Raised when a node starts being renamed in place: the view focuses its text box and selects the name.</summary>
    public event Action<ProjectTreeNode>? RenameStarted;

    private ProjectTreeNode? _renaming;

    /// <summary>
    /// Rename (F2, the menu, or a slow second click on a selected name): the name turns into a text box in the tree.
    /// Enter or clicking away renames (<see cref="CommitRenameAsync"/>), Esc cancels.
    /// </summary>
    [RelayCommand]
    private void Rename(ProjectTreeNode? node)
    {
        if (!CanChange(node))
            return;
        _renaming?.IsRenaming = false;
        _renaming = node;
        Workspace.SelectedNode = node;
        node!.IsRenaming = true;
        RenameStarted?.Invoke(node);
    }

    /// <summary>Leave the in-place rename without renaming.</summary>
    public void CancelRename(ProjectTreeNode node)
    {
        node.IsRenaming = false;
        if (ReferenceEquals(_renaming, node))
            _renaming = null;
    }

    /// <summary>
    /// The in-place rename was confirmed: rename the file or folder (open tabs follow it, the project too). Renaming
    /// the file a type is named after (Foo.cs, or Foo.axaml with its code-behind) first asks whether to rename the type too.
    /// </summary>
    public async Task CommitRenameAsync(ProjectTreeNode node, string name)
    {
        if (!node.IsRenaming)
            return;   // already done (Enter, then the text box losing focus as it hides)
        CancelRename(node);
        name = name.Trim();
        if (name.Length == 0 || name == node.Name)
            return;
        if (FileOperations.InvalidNameReason(name) is { } reason)
        {
            Status(reason);
            return;
        }

        if (await TypeNamedAfterAsync(node.FullPath, name) is var (client, codeFile, type, newType, ns))
        {
            var oldType = TypeFileRename.TypeNameOf(node.FullPath)!;
            var kind = TypeFileRename.KindName(type.Kind);
            var choice = await _dialogs.ChooseAsync("Rename File",
                $"Also rename the {kind} '{oldType}' to '{newType}', and every reference to it?", [$"Rename {Capitalised(kind)} Too", "File Only"]);
            if (choice is null)
                return;
            if (choice != "File Only" && !await RenameTypeAsync(client, codeFile, type, ns, oldType, newType))
                return;
        }
        await RenameFileAsync(node.FullPath, name);

        static string Capitalised(string word) => char.ToUpperInvariant(word[0]) + word[1..];
    }

    /// <summary>
    /// Rename a file or folder on disk: its open tabs are closed and reopened at the new path (unsaved changes go
    /// with them), the project follows, and the tree shows it selected. Also asked for by the editor's Rename
    /// (<see cref="RenameFileMessage"/>) once it has renamed the type the file is named after.
    /// </summary>
    public async Task RenameFileAsync(string path, string name)
    {
        var reopen = ReleaseOpenDocuments(path);
        var node = FindNode(path);
        string renamed;
        try
        {
            renamed = FileOperations.Rename(path, name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Reopen(reopen, path, path);
            Status($"Couldn't rename '{Path.GetFileName(path)}': {ex.Message}");
            return;
        }

        Reopen(reopen, path, renamed);
        await UpdateProjectPathsAsync(path, renamed);
        if (File.Exists(renamed + ".cs") && !File.Exists(path + ".cs") && FileKinds.IsAxaml(renamed))
            await UpdateProjectPathsAsync(path + ".cs", renamed + ".cs");   // the code-behind went with it
        if (node is not null)
            await ReloadAsync(node, select: renamed);
    }

    /// <summary>
    /// When renaming <paramref name="path"/> to <paramref name="name"/> renames the type it's named after (Foo.cs to
    /// Bar.cs, and Foo.cs declares type Foo): the C# server, the file declaring it, the type and its new name.
    /// Null otherwise, or when the server can't tell (not started yet): then it's just a file rename.
    /// </summary>
    private async Task<(LspClient Client, string CodeFile, LspDocumentSymbol Type, string NewType, string? Namespace)?> TypeNamedAfterAsync(string path, string name)
    {
        if (TypeFileRename.TypeNameOf(path) is not { } oldType
            || TypeFileRename.TypeNameOf(name) is not { } newType
            || newType == oldType
            || !TypeFileRename.IsIdentifier(newType)
            || TypeFileRename.RenamedFileName(path, newType) != name   // Foo.cs to Bar.txt isn't renaming the type
            || TypeFileRename.CodeFileOf(path) is not { } codeFile)
            return null;
        try
        {
            if (await _languages.ClientForLanguageAsync(LanguageIds.CSharp) is not { SupportsRename: true } client)
                return null;
            _languages.ConnectionFor(_openDocuments.Find(codeFile))?.Sync.Flush();
            var symbols = await client.DocumentSymbolsAsync(FileUris.FromPath(codeFile));
            if (TypeFileRename.FindType(symbols, oldType) is not { } type)
                return null;
            var text = _openDocuments.Find(codeFile)?.Document.Text ?? await File.ReadAllTextAsync(codeFile);
            return (client, codeFile, type, newType, TypeFileRename.XamlNamespaceOf(text, symbols, type));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;   // no question: the file is renamed on its own
        }
    }

    /// <summary>
    /// Rename the type through Roslyn (C# files), the view's x:Class and its uses in the workspace's .axaml, leaving
    /// the changed files open and unsaved, as the editor's Rename does. False (and a message) if it failed: then the
    /// file isn't renamed either.
    /// </summary>
    private async Task<bool> RenameTypeAsync(LspClient client, string codeFile, LspDocumentSymbol type, string? ns, string oldType, string newType)
    {
        try
        {
            var start = type.SelectionRange;
            var replacements = LspHelpers.ParseWorkspaceEdit(
                await client.RenameAsync(FileUris.FromPath(codeFile), start.StartLine, start.StartChar, newType));
            foreach (var path in replacements.Keys.Where(path => !FileKinds.IsCSharp(path)).ToList())
                replacements.Remove(path);   // C# files only, as the editor's Rename
            var view = TypeFileRename.FileToRename(codeFile);
            foreach (var (path, xamlEdits) in await _edits.XamlTypeRenameEditsAsync(view != codeFile ? view : null, ns, oldType, newType))
                replacements[path] = xamlEdits;
            if (replacements.Count == 0)
            {
                Status($"The language server returned no changes for renaming '{oldType}'.");
                return false;
            }
            _edits.Apply(replacements);
            Status($"Renamed '{oldType}' to '{newType}' in {replacements.Count} file(s). Review and save the modified documents.");
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Status($"Couldn't rename '{oldType}': {ex.Message}");
            return false;
        }
    }

    /// <summary>Whether files dragged in from outside (the file manager) can be dropped on the node.</summary>
    public bool CanDropFiles(ProjectTreeNode target) => FolderFor(target) is not null;

    /// <summary>
    /// Files or folders dragged in from outside the IDE (the file manager): copied into the target's folder.
    /// A name that's taken gets "name - Copy" (as Paste); an .axaml brings its .axaml.cs, so a dropped
    /// .axaml.cs whose .axaml was dropped too isn't copied twice.
    /// </summary>
    public async Task DropFilesAsync(IReadOnlyList<string> paths, ProjectTreeNode target)
    {
        if (FolderFor(target) is not { } folder)
            return;
        var dropped = paths.Select(Path.TrimEndingDirectorySeparator).ToHashSet(StringComparer.Ordinal);
        var copied = new List<string>();
        foreach (var source in dropped)
        {
            if (source.EndsWith(".axaml.cs", StringComparison.OrdinalIgnoreCase) && dropped.Contains(source[..^3]))
                continue;
            try
            {
                copied.Add(await Task.Run(() => FileOperations.Paste(source, folder, move: false)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status($"Couldn't copy '{Path.GetFileName(source)}': {ex.Message}");
            }
        }
        if (copied.Count == 0)
            return;
        await ReloadAsync(target, select: copied[^1]);
        Status(copied.Count == 1 ? $"Copied {Path.GetFileName(copied[0])} into {Path.GetFileName(folder)}." : $"Copied {copied.Count} items into {Path.GetFileName(folder)}.");
    }

    /// <summary>A node dragged out to another app was moved there (the file manager took it): drop it from the tree.</summary>
    public async Task DraggedOutAsync(ProjectTreeNode node)
    {
        if (File.Exists(node.FullPath) || Directory.Exists(node.FullPath))
            return;   // copied, not moved
        foreach (var document in DocumentsUnder(node.FullPath).Where(document => !document.IsDirty))
            _openDocuments.Close(document, force: true);
        await UpdateProjectPathsAsync(node.FullPath, null);
        await ReloadAsync(node);
        Status($"'{node.Name}' was moved out of the workspace.");
    }

    /// <summary>
    /// Move to the trash after asking; if there's no trash here, offer to delete permanently. A file's nested files
    /// (an .axaml's code-behind) go with it, and the question names them.
    /// </summary>
    [RelayCommand]
    private async Task Delete(ProjectTreeNode? node)
    {
        if (!CanChange(node))
            return;
        var isFolder = Directory.Exists(node!.FullPath);
        List<string> nested = isFolder ? [] : NestedFiles(node);
        List<string> paths = [node.FullPath, .. nested];
        var open = paths.SelectMany(DocumentsUnder).Distinct().ToList();
        var unsaved = open.Any(document => document.IsDirty);
        var what = isFolder ? $"the folder '{node.Name}' and everything in it"
            : nested.Count == 0 ? $"'{node.Name}'"
            : $"'{node.Name}' and {string.Join(", ", nested.Select(path => $"'{Path.GetFileName(path)}'"))} nested under it";
        if (!await _dialogs.ConfirmAsync("Delete",
                $"Move {what} to the trash?" + (unsaved ? " It has unsaved changes, which will be lost." : ""), "Delete"))
            return;

        foreach (var document in open)
            _openDocuments.Close(document, force: true);

        var permanently = false;
        foreach (var path in paths)
        {
            try
            {
                if (permanently || !await Task.Run(() => FileOperations.TryMoveToTrash(path)))
                {
                    if (!permanently && !await _dialogs.ConfirmAsync("Delete Permanently",
                            $"There's no trash available here. Delete {what} permanently? This can't be undone.", "Delete Permanently"))
                        break;
                    permanently = true;
                    await Task.Run(() => FileOperations.DeletePermanently(path));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status($"Couldn't delete '{Path.GetFileName(path)}': {ex.Message}");
            }

            if (!File.Exists(path) && !Directory.Exists(path))
                await UpdateProjectPathsAsync(path, null);
        }
        await ReloadAsync(node);
    }

    /// <summary>
    /// The files shown nested under a file in the tree (an .axaml's code-behind), plus its code-behind by name in case
    /// the tree doesn't nest it.
    /// </summary>
    private static List<string> NestedFiles(ProjectTreeNode node)
    {
        var nested = node.Children
            .Where(child => child.Kind == NodeKind.File && File.Exists(child.FullPath))
            .Select(child => child.FullPath)
            .ToList();
        if (FileOperations.CodeBehindOf(node.FullPath) is { } codeBehind
            && !nested.Contains(codeBehind, StringComparer.OrdinalIgnoreCase))
            nested.Add(codeBehind);
        return nested;
    }

    // ------------------------------------------------------------- helpers

    /// <summary>The folder a paste goes into: the node itself if it's a folder (or a project's folder), else its folder.</summary>
    private static string? FolderFor(ProjectTreeNode node) => node.Kind switch
    {
        NodeKind.Directory or NodeKind.Folder or NodeKind.SolutionItems => node.FullPath.Length > 0 ? node.FullPath : null,
        NodeKind.Project or NodeKind.Solution or NodeKind.File => Path.GetDirectoryName(node.FullPath),
        _ => null
    };

    /// <summary>
    /// A file or folder moved (or was deleted: newPath null): fix the paths its project's .csproj names it by,
    /// e.g. &lt;AvaloniaResource Include="..."&gt; or &lt;ApplicationIcon&gt;.
    /// </summary>
    private async Task UpdateProjectPathsAsync(string oldPath, string? newPath)
    {
        if (_model.FindProjectForDocument(oldPath) is not { } project)
            return;   // not in a project
        try
        {
            await Task.Run(() => _model.Host.MoveItem(project, oldPath, newPath));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            Status($"Couldn't update {Path.GetFileName(project)}: {ex.Message}");
        }
    }

    private List<OpenDocument> DocumentsUnder(string path)
        => [.. _openDocuments.Documents.Where(document => FileOperations.IsSameOrInside(document.Path, path))];

    /// <summary>
    /// The open documents closed while their files move, as they were: each one's caret and scroll position, which
    /// was in front, and unsaved text by path.
    /// </summary>
    private sealed record ClosedDocuments(
        List<(string Path, int Caret, double VerticalOffset, double HorizontalOffset)> Documents,
        string? Active,
        Dictionary<string, string> Unsaved);

    /// <summary>
    /// Close the open documents at or under <paramref name="path"/> before it moves, remembering their unsaved
    /// changes, so <see cref="Reopen"/> can open them at the new place with those changes.
    /// </summary>
    private ClosedDocuments ReleaseOpenDocuments(string path)
    {
        var open = DocumentsUnder(path);
        if (FileOperations.CodeBehindOf(path) is { } codeBehind)
            open.AddRange(DocumentsUnder(codeBehind));   // it moves with the .axaml (Reopen maps it to the new place)
        var closed = new ClosedDocuments(
            [.. open.Select(document => (document.Path, document.CaretOffset, document.VerticalOffset, document.HorizontalOffset))],
            open.Contains(_openDocuments.Active!) ? _openDocuments.Active!.Path : null,
            open.Where(document => document.IsDirty).ToDictionary(document => document.Path, document => document.Document.Text));
        foreach (var document in open)
            _openDocuments.Close(document, force: true);
        return closed;
    }

    /// <summary>Open the documents closed by <see cref="ReleaseOpenDocuments"/> again at their new paths, as they were.</summary>
    private void Reopen(ClosedDocuments closed, string oldPath, string newPath)
    {
        foreach (var (path, caret, verticalOffset, horizontalOffset) in closed.Documents)
        {
            var moved = newPath + path[oldPath.Length..];
            try
            {
                var document = _openDocuments.Open(moved);
                if (closed.Unsaved.TryGetValue(path, out var text))
                    document.Document.Replace(0, document.Document.TextLength, text);
                document.CaretOffset = Math.Min(caret, document.Document.TextLength);
                document.VerticalOffset = verticalOffset;
                document.HorizontalOffset = horizontalOffset;
                if (path == closed.Active)
                    _openDocuments.Active = document;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status($"Couldn't reopen '{Path.GetFileName(moved)}': {ex.Message}");
            }
        }
    }

    private ProjectTreeNode? FindNode(string path)
        => Workspace.Roots.Select(root => WorkspaceViewModel.FindByPath(root, path)).FirstOrDefault(node => node is not null);

    /// <summary>Reload the folder or project around <paramref name="node"/>, then select <paramref name="select"/> if it's there.</summary>
    private async Task ReloadAsync(ProjectTreeNode node, string? select = null)
    {
        var reloaded = await Workspace.ReloadAroundAsync(node);
        if (select is not null && reloaded is not null && WorkspaceViewModel.FindByPath(reloaded, select) is { } selected)
            Workspace.SelectedNode = selected;
    }
}
