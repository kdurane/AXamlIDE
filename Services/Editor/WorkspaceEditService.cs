using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Languages;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Workspace;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.Services.Editor;

/// <summary>
/// Applies LSP workspace edits (rename, code actions, server-initiated edits) to the documents
/// themselves, so it works the same whichever editor (or none) is showing them.
/// </summary>
public sealed class WorkspaceEditService
{
    private readonly IDocumentHost _documents;
    private readonly IMessenger _messenger;

    public WorkspaceEditService(IDocumentHost documents, LanguageSessionService languages, IMessenger messenger)
    {
        _documents = documents;
        _messenger = messenger;

        // A delegate rather than a message because the server needs the bool result back.
        languages.WorkspaceEditRequested = ApplyServerEditAsync;
    }

    public void Apply(Dictionary<string, List<(LspRange Range, string NewText)>> changes)
    {
        var prepared = new List<(OpenDocument Document, List<(int Start, int End, string Text)> Edits)>();
        foreach (var (path, textEdits) in changes)
        {
            var document = _documents.Open(path);
            if (document.IsReadOnly)
                throw new InvalidOperationException($"Cannot apply an edit to read-only document '{path}'.");
            var offsets = textEdits.Select(edit =>
            {
                var start = document.OffsetOf(edit.Range.StartLine, edit.Range.StartChar);
                var end = document.OffsetOf(edit.Range.EndLine, edit.Range.EndChar);
                return end < start
                    ? throw new InvalidOperationException($"The edit has an invalid range for '{path}'.")
                    : (Start: start, End: end, Text: edit.NewText);
            }).OrderByDescending(edit => edit.Start).ToList();

            for (var index = 1; index < offsets.Count; index++)
                if (offsets[index - 1].Start < offsets[index].End)
                    throw new InvalidOperationException($"The edit has overlapping ranges for '{path}'.");

            prepared.Add((document, offsets));
        }

        foreach (var (document, edits) in prepared)
            document.EditKeepingView(() =>
            {
                foreach (var (Start, End, Text) in edits)
                    document.Document.Replace(Start, End - Start, Text);
            });

        // The caret and the view stay where they are, as in Visual Studio and VS Code: a quick fix that adds a
        // using at the top doesn't take you there (the editor's ScrollAnchorController keeps the view still).
    }

    /// <summary>
    /// Applies a whole LSP workspace edit: creates the files it creates (left empty on disk until saved, like the
    /// other edited documents), then its text edits. False when there was nothing to do.
    /// </summary>
    public bool Apply(JsonElement workspaceEdit)
    {
        var createdPaths = new List<string>();
        foreach (var path in LspHelpers.FilesToCreate(workspaceEdit))
        {
            if (System.IO.File.Exists(path))
                continue;
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllText(path, "");
            createdPaths.Add(path);
        }

        var changes = LspHelpers.ParseWorkspaceEdit(workspaceEdit);

        if (changes.Count > 0)
            Apply(changes);

        if (createdPaths.Count > 0)
            _messenger.Send(new FilesCreatedMessage(createdPaths));

        return createdPaths.Count > 0 || changes.Count > 0;
    }

    /// <summary>Applies an edit the language server pushed to us (workspace/applyEdit).</summary>
    public Task<bool> ApplyServerEditAsync(JsonElement workspaceEdit)
        => Dispatcher.UIThread.InvokeAsync(() =>
        {
            try
            {
                if (!Apply(workspaceEdit))
                    return false;
                Status("Applied language-server edits. Review and save modified documents.");
                return true;
            }
            catch (Exception ex)
            {
                Status($"Couldn't apply language-server edits: {ex.Message}");
                return false;
            }
        }).GetTask();

    /// <summary>
    /// The .axaml side of renaming type <paramref name="oldName"/>, which Roslyn's rename leaves out: the view's
    /// x:Class (for a class in <paramref name="view"/>'s code-behind) and every prefixed use of the type in the
    /// workspace's .axaml files (open ones as edited), when <paramref name="ns"/> says which namespace it's in.
    /// </summary>
    public async Task<Dictionary<string, List<(LspRange Range, string NewText)>>> XamlTypeRenameEditsAsync(
        string? view, string? ns, string oldName, string newName)
    {
        var edits = new Dictionary<string, List<(LspRange Range, string NewText)>>(StringComparer.OrdinalIgnoreCase);
        var views = ns is null ? [] : (await _documents.GetWorkspaceFilesAsync())
            .Where(path => path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase));
        if (view is not null)
            views = views.Append(view);
        foreach (var path in views.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var text = _documents.Find(path)?.Document.Text
                       ?? (System.IO.File.Exists(path) ? await System.IO.File.ReadAllTextAsync(path) : null);
            if (text is null)
                continue;
            var fileEdits = ns is null ? [] : TypeFileRename.XamlUseEdits(text, ns, oldName, newName);
            if (string.Equals(path, view, StringComparison.OrdinalIgnoreCase)
                && TypeFileRename.XClassLspEdit(text, oldName, newName) is { } xClass)
                fileEdits.Insert(0, xClass);
            if (fileEdits.Count > 0)
                edits[path] = fileEdits;
        }
        return edits;
    }

    private void Status(string text) => _messenger.Send(new StatusMessage(text));
}
