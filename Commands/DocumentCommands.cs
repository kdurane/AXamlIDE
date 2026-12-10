using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Languages;
using AXamlIDE.ViewModels;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.Commands;

/// <summary>
/// Commands on documents that work the same from any window: they act on the given document, or on
/// <see cref="DocumentManager.Active"/> (the selected tab, wherever it is) when the parameter is null.
/// Used by menus, the KeyMap and every tab strip.
/// </summary>
public sealed partial class DocumentCommands(
    DocumentManager documents,
    DocumentSaveService saver,
    LanguageSessionService languages,
    IDialogService dialogs,
    IMessenger messenger,
    PreviewSessions previews)
{
    /// <summary>
    /// View > Select Element in Preview (Ctrl+Shift+C, the browsers' key): the selected AXAML tab's preview select mode
    /// on or off. Its preview's own Select button toggles the same thing.
    /// </summary>
    [RelayCommand]
    private void TogglePreviewSelect()
    {
        if (documents.Active is { } active && previews.Find(active) is { } preview)
            preview.IsSelectMode = !preview.IsSelectMode;
        else
            messenger.Send(new StatusMessage("Select Element works in an AXAML file's preview."));
    }

    /// <summary>View > Restart Preview: a fresh designer host for the selected AXAML tab (its pane has the button too).</summary>
    [RelayCommand]
    private void RestartPreview()
    {
        if (documents.Active is { } active && previews.Find(active) is { } preview)
            preview.Restart();
        else
            messenger.Send(new StatusMessage("Restart Preview works in an AXAML file's preview."));
    }

    /// <summary>File > Save (Ctrl+S): the given document, else the selected tab's, or the file a diff tab in front edits.</summary>
    [RelayCommand]
    private Task SaveDocumentAsync(OpenDocument? document)
        => (document ?? documents.Active ?? documents.PageDocument) is { } target ? saver.SaveAsync(target) : Task.CompletedTask;

    /// <summary>File > Save All (Ctrl+Shift+S): every document with unsaved changes.</summary>
    [RelayCommand]
    private async Task SaveAllAsync()
    {
        var dirty = documents.Documents.Count(d => d.IsDirty && !d.IsReadOnly);
        if (dirty == 0)
        {
            messenger.Send(new StatusMessage("No unsaved changes."));
            return;
        }
        if (await saver.SaveAllAsync())
            messenger.Send(new StatusMessage(dirty == 1 ? "1 file saved." : $"{dirty} files saved."));
    }

    /// <summary>
    /// File > Save As...: write the document's text to a new file, and carry on editing that file in the same tab
    /// (the original is left as it is on disk, as in Visual Studio).
    /// </summary>
    [RelayCommand]
    private async Task SaveDocumentAsAsync(OpenDocument? document)
    {
        if ((document ?? documents.Active) is not { } target)
            return;
        if (await dialogs.PickSaveFileAsync(target.Path) is not { } path)
            return;
        if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(target.Path), StringComparison.OrdinalIgnoreCase))
        {
            await saver.SaveAsync(target);   // the same file: a plain save
            return;
        }

        try
        {
            File.WriteAllText(path, target.Document.Text, target.Encoding);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            messenger.Send(new StatusMessage($"Couldn't save '{Path.GetFileName(path)}': {ex.Message}"));
            return;
        }

        // Carry on in the new file: its tab takes the old one's place (the text is identical, so nothing is lost).
        documents.Close(target, force: true);
        documents.Active = documents.Open(path);
        messenger.Send(new StatusMessage($"Saved as {Path.GetFileName(path)}."));
    }

    private const string ReopenWithEncoding = "Reopen with Encoding";
    private const string SaveWithEncoding = "Save with Encoding";

    /// <summary>
    /// File > Change File Encoding, and a click on the encoding in the status bar (VS Code's; Rider's Reload / Convert;
    /// Visual Studio's Save with Encoding): reopen the file as another encoding when it reads wrong ("�" where a "—"
    /// should be), or save it in another one.
    /// </summary>
    [RelayCommand]
    private async Task ChangeEncodingAsync(OpenDocument? document)
    {
        if ((document ?? documents.Active) is not { } target)
            return;

        var current = FileEncodings.Name(target.Encoding);
        string[] actions = target.IsReadOnly ? [ReopenWithEncoding] : [ReopenWithEncoding, SaveWithEncoding];
        if (await dialogs.PickAsync("File Encoding", $"'{target.Title}' is {current}. Reopen it as another encoding, or save it in one?", actions)
            is not { } action)
            return;

        var reopen = action == ReopenWithEncoding;
        var names = FileEncodings.Choices.Select(choice => choice.Name == current ? $"{choice.Name}  (current)" : choice.Name).ToArray();
        var prompt = reopen
            ? "Read the file as this encoding (when it shows \"�\" or odd letters, it's in another one)."
            : "Write the file in this encoding (it's written straight away).";
        if (await dialogs.PickAsync(action, prompt, names) is not { } picked)
            return;
        var encoding = FileEncodings.Choices[Array.IndexOf(names, picked)].Encoding;

        if (reopen)
        {
            if (target.IsDirty && !await dialogs.ConfirmAsync(ReopenWithEncoding,
                    $"'{target.Title}' has unsaved changes. Reopening reads the file again and drops them (Undo brings them back).", "Reopen"))
                return;
            if (!target.ReopenWithEncoding(encoding))
            {
                messenger.Send(new StatusMessage($"Couldn't read '{target.Title}' just now."));
                return;
            }
            messenger.Send(new StatusMessage($"Reopened {target.Title} as {FileEncodings.Name(encoding)}."));
        }
        else
        {
            var missing = FileEncodings.Unrepresentable(target.Document.Text, encoding);
            if (missing.Count > 0 && await dialogs.WarnAsync(SaveWithEncoding,
                    $"{FileEncodings.Name(encoding)} can't hold every character in '{target.Title}': these would be saved as \"?\".",
                    ["Save Anyway"], [.. missing.Take(20).Select(c => $"{c}  (U+{char.ConvertToUtf32(c, 0):X4})")]) is null)
                return;

            var previous = target.Encoding;
            target.SetEncoding(encoding);
            if (!await saver.SaveAsync(target))
            {
                target.SetEncoding(previous);   // not written: still in the old one
                return;
            }
            messenger.Send(new StatusMessage($"Saved {target.Title} as {FileEncodings.Name(encoding)}."));
        }
        messenger.Send(new EditorStateChangedMessage());   // the status bar shows the new encoding
    }

    /// <summary>
    /// Close a tab, asking about unsaved changes first. The tab to its right (or the new last tab)
    /// becomes active if the closed tab was the active one.
    /// </summary>
    [RelayCommand]
    private async Task CloseDocumentAsync(OpenDocument? document)
    {
        document ??= documents.Active;
        if (document is null)
            return;

        var index = documents.Documents.IndexOf(document);
        var wasActive = ReferenceEquals(documents.Active, document);
        if (!await CloseAsync(document))
            return;

        // Only when the active tab closed: with a diff in front (no active document), closing a background tab
        // mustn't bring another editor to the front.
        var open = documents.Documents;
        if (wasActive && open.Count > 0 && documents.Active is null)
            documents.Active = open[Math.Min(index, open.Count - 1)];
    }

    /// <summary>Window > Close All Documents: every tab, asking about each with unsaved changes (Cancel keeps them all).</summary>
    [RelayCommand]
    private Task CloseAllAsync() => CloseManyAsync([.. documents.Documents]);

    /// <summary>The tab's menu: Close All But This (pinned tabs stay too, as in Visual Studio).</summary>
    [RelayCommand]
    private Task CloseOthersAsync(OpenDocument? keep)
    {
        keep ??= documents.Active;
        return CloseManyAsync([.. documents.Documents.Where(d => !ReferenceEquals(d, keep) && !d.IsPinned)]);
    }

    /// <summary>Window > Close All But Pinned: every tab that isn't pinned.</summary>
    [RelayCommand]
    private Task CloseAllButPinnedAsync() => CloseManyAsync([.. documents.Documents.Where(d => !d.IsPinned)]);

    // ---------------------------------------------------------------- bookmarks (Visual Studio's)

    /// <summary>Edit > Bookmarks > Toggle Bookmark (Ctrl+K, Ctrl+K): on the caret's line.</summary>
    [RelayCommand]
    private void ToggleBookmark()
    {
        if (documents.Active is { } document)
            document.ToggleBookmark(document.Document.GetLineByOffset(Math.Min(document.CaretOffset, document.Document.TextLength)).LineNumber);
    }

    /// <summary>Edit > Bookmarks > Next Bookmark (Ctrl+K, Ctrl+N): the next one after the caret, on through the open
    /// documents in tab order, and round to the first.</summary>
    [RelayCommand]
    private void NextBookmark() => GoToBookmark(forward: true);

    /// <summary>Edit > Bookmarks > Previous Bookmark (Ctrl+K, Ctrl+P).</summary>
    [RelayCommand]
    private void PreviousBookmark() => GoToBookmark(forward: false);

    /// <summary>Edit > Bookmarks > Clear Bookmarks (Ctrl+K, Ctrl+L): in every open document, as VS's Delete All Bookmarks.</summary>
    [RelayCommand]
    private void ClearBookmarks()
    {
        foreach (var document in documents.Documents)
            document.ClearBookmarks();
    }

    private void GoToBookmark(bool forward)
    {
        var all = documents.Documents
            .SelectMany((document, index) => document.BookmarkLines.Select(line => (Index: index, Document: document, Line: line)))
            .ToList();
        if (all.Count == 0)
        {
            messenger.Send(new StatusMessage("There are no bookmarks. Add one with Toggle Bookmark."));
            return;
        }

        var here = documents.Active is { } active
            ? (Index: documents.Documents.IndexOf(active),
               Line: active.Document.GetLineByOffset(Math.Min(active.CaretOffset, active.Document.TextLength)).LineNumber)
            : (Index: -1, Line: 0);
        var target = forward
            ? all.FirstOrDefault(b => b.Index > here.Index || b.Index == here.Index && b.Line > here.Line, all[0])
            : all.LastOrDefault(b => b.Index < here.Index || b.Index == here.Index && b.Line < here.Line, all[^1]);
        messenger.Send(new NavigateToSearchResultMessage(new WorkspaceSearchResult(target.Document.Path, target.Line, 0, ""), ""));
    }

    /// <summary>Window > Pin Tab (Ctrl+K, Shift+Enter), the tab's pin button and its menu: pin the tab, or unpin it.</summary>
    [RelayCommand]
    private void TogglePin(OpenDocument? document)
    {
        document ??= documents.Active;
        document?.IsPinned = !document.IsPinned;
    }

    /// <summary>
    /// Close these documents, asking about every unsaved one first; nothing is closed (and false comes back)
    /// if the user cancels or a save fails. Used by a floating window's close button.
    /// </summary>
    public Task<bool> CloseDocumentsAsync(IReadOnlyList<OpenDocument> targets) => CloseManyAsync(targets);

    private async Task<bool> CloseManyAsync(IReadOnlyList<OpenDocument> targets)
    {
        // One question for all the unsaved ones, as Visual Studio asks.
        var dirty = targets.Where(d => d.IsDirty).ToArray();
        var choice = dirty.Length == 0 ? SaveChoice.Discard : await dialogs.AskSaveAsync(dirty);
        if (choice == SaveChoice.Cancel)
            return false;

        if (choice == SaveChoice.Save)
            foreach (var document in dirty)
                if (!await saver.SaveAsync(document))
                    return false;   // a save failed: keep everything open

        var active = documents.Active;
        foreach (var document in targets)
            documents.Close(document, force: true);

        if (active is not null && documents.Active is null && documents.Documents.Count > 0)
            documents.Active = documents.Documents.Contains(active) ? active : documents.Documents[^1];
        return true;
    }

    private async Task<bool> CloseAsync(OpenDocument document)
    {
        if (document.IsDirty)
        {
            switch (await dialogs.AskSaveAsync(document))
            {
                case SaveChoice.Cancel: return false;
                case SaveChoice.Save:
                    if (!await saver.SaveAsync(document)) return false;   // keep the tab if the save failed
                    break;
            }
        }

        documents.Close(document, force: true);
        return true;
    }

    [RelayCommand]
    private async Task FormatDocumentAsync(OpenDocument? document)
    {
        if ((document ?? documents.Active) is not { } target)
        {
            messenger.Send(new StatusMessage("Open a document to format it."));
            return;
        }

        await languages.FormatDocumentAsync(target, reportUnchanged: true);
    }
}
