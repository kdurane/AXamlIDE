using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Avalonia.Threading;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Indentation;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Snippets;
using AXamlIDE.Services.Settings;
using AXamlIDE.Services.Xaml;
using CommunityToolkit.Mvvm.Messaging;
using AXamlIDE.Shell;

namespace AXamlIDE.Services.Languages;

/// <summary>
/// Connects open documents to their language servers: didOpen/didChange/didSave/didClose,
/// diagnostics (pushed and pulled), formatting, and restarting the servers.
///
/// It watches <see cref="DocumentManager"/> by itself, so nobody has to tell it when a file
/// opens or closes. Results go out as messages: <see cref="DiagnosticsChangedMessage"/> and
/// <see cref="StatusMessage"/> (formatting results). The servers' own state is shown by the status bar, which reads
/// <see cref="LspManager.Summary"/>.
/// </summary>
public sealed partial class LanguageSessionService
{
    private readonly DocumentManager _documents;
    private readonly LspManager _servers;
    private readonly IMessenger _messenger;
    private readonly IEditorSettings _settings;
    private readonly Dictionary<OpenDocument, DocumentConnection> _connections = [];

    /// <summary>
    /// A pause in typing C#: Roslyn reruns the source generators (see <see cref="LspClient.RefreshSourceGenerators"/>),
    /// so a new [RelayCommand] method's SaveCommand is in the completion list without saving first, as in Rider.
    /// </summary>
    private readonly DispatcherTimer _generatorRefresh = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private LspClient? _generatorClient;
    // An edit can change other files' errors (a property's type changed in a model), but Roslyn only tells us about
    // the file edited: once typing pauses, the other open files are asked again, as VS Code does.
    private readonly DispatcherTimer _othersRefresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private OpenDocument? _othersEdited;

    /// <summary>The open folder/solution: where the XAML formatter stops looking for Settings.XamlStyler.</summary>
    private string? _workspaceRoot;

    public LanguageSessionService(DocumentManager documents, LspManager servers, IEditorSettings settings, IMessenger messenger)
    {
        _documents = documents;
        _servers = servers;
        _settings = settings;
        _messenger = messenger;

        // Some settings are server options (Roslyn's inlay hints, its completion of unimported types).
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IEditorSettings.Features))
                _servers.SettingsChanged();
        };

        _documents.Opened += OnDocumentOpened;
        _documents.Closing += OnDocumentClosing;
        _documents.Saving += OnDocumentSaving;
        _documents.Saved += OnDocumentSaved;

        _servers.DiagnosticsPublished += OnDiagnosticsPublished;
        _servers.DiagnosticsRefreshNeeded += OnDiagnosticsRefreshNeeded;
        _servers.WorkspaceEditHandler = edit => WorkspaceEditRequested?.Invoke(edit) ?? Task.FromResult(false);

        _xamlChanged.Tick += OnXamlChangedTick;

        _othersRefresh.Tick += (_, _) =>
        {
            _othersRefresh.Stop();
            if (_othersEdited is { } edited && ConnectionFor(edited) is { } source)
                foreach (var (document, connection) in _connections.ToArray())
                    if (document != edited && ReferenceEquals(connection.Client, source.Client))
                        PullDiagnosticsAsync(document).Forget();
            _othersEdited = null;
        };
        _generatorRefresh.Tick += (_, _) =>
        {
            _generatorRefresh.Stop();
            _generatorClient?.RefreshSourceGenerators();
            _generatorClient = null;
        };
    }

    /// <summary>Raised once a document is connected to its server (<see cref="ConnectionFor"/> is non-null from then on).</summary>
    public event Action<OpenDocument>? ClientAttached;

    /// <summary>The document's language-server connection, or null if it has none (yet, or for its language).</summary>
    public DocumentConnection? ConnectionFor(OpenDocument? document)
        => document is not null && _connections.TryGetValue(document, out var connection) ? connection : null;

    /// <summary>Shorthand for <c>ConnectionFor(document)?.Client</c>.</summary>
    public LspClient? ClientFor(OpenDocument? document) => ConnectionFor(document)?.Client;

    /// <summary>The server for a language (starting it if needed), without needing a document of it open.</summary>
    public Task<LspClient?> ClientForLanguageAsync(string languageId) => _servers.GetClientAsync(languageId);

    /// <summary>
    /// Applies an edit the server pushed (workspace/applyEdit). Set by the editor, which owns
    /// text editing. A delegate rather than a message because the server needs the result.
    /// </summary>
    public Func<JsonElement, Task<bool>>? WorkspaceEditRequested { get; set; }

    // ---------------------------------------------------------------- workspace

    /// <summary>A folder or solution was opened: (re)start servers rooted there and reattach documents.</summary>
    public void SetWorkspace(LspWorkspace workspace)
    {
        _workspaceRoot = workspace.RootPath;
        _servers.SetWorkspace(workspace);
        ReattachDocuments();
    }

    public void ClearWorkspace()
    {
        _workspaceRoot = null;
        _servers.ClearWorkspace();
    }

    public void Restart()
    {
        _servers.Restart();
        ReattachDocuments();
    }

    private void ReattachDocuments()
    {
        foreach (var connection in _connections.Values)
            connection.Dispose();
        _connections.Clear();
        DetachXamlInputs();

        foreach (var document in _documents.Documents)
        {
            // A file no server handles has no server diagnostics to clear; AXAML's are XamlAnalysisService's own.
            if (!_servers.Handles(document.LanguageId))
                continue;
            document.ClearDiagnostics();
            _messenger.Send(new DiagnosticsChangedMessage(document));
            AttachAsync(document).Forget();
        }
        foreach (var document in _documents.Documents)
            if (IsXamlInput(document))
                AttachXamlInputAsync(document).Forget();
    }

    // ---------------------------------------------------------- document lifecycle

    private void OnDocumentOpened(OpenDocument document)
    {
        if (!document.IsReadOnly && _servers.Handles(document.LanguageId))
            AttachAsync(document).Forget();
        if (IsXamlInput(document))
            AttachXamlInputAsync(document).Forget();
    }

    private async Task AttachAsync(OpenDocument document)
    {
        // Never in the middle of an edit: a document can open from inside one (a diff's first edit makes its text the
        // file's own document, from Changing), and didOpen would then send the text from before that edit while the
        // sync below, hooked too late for it, never sends the edit either. After the edit, didOpen has it.
        await Task.Yield();
        var generation = _servers.Generation;
        var client = await _servers.GetClientAsync(document.LanguageId);
        if (client is null || generation != _servers.Generation
                           || !_documents.Documents.Contains(document) || _connections.ContainsKey(document))
            return;

        client.DidOpen(document.Uri, document.LanguageId, 1, document.Document.Text);
        var connection = new DocumentConnection(client, new DocumentSync(document.Document, client, document.Uri));
        _connections[document] = connection;
        ClientAttached?.Invoke(document);
        connection.Sync.Flushed += () =>
        {
            if (client.SupportsPullDiagnostics)
            {
                PullDiagnosticsAsync(document).Forget();
                _othersEdited = document;
                _othersRefresh.Stop();
                _othersRefresh.Start();   // restart: once typing pauses
            }
            if (document.LanguageId == LanguageIds.CSharp)
            {
                _generatorClient = client;
                _generatorRefresh.Stop();
                _generatorRefresh.Start();   // restart: once typing pauses
            }
        };

        if (client.SupportsPullDiagnostics)
            PullDiagnosticsAsync(document).Forget();
    }

    private void OnDocumentClosing(OpenDocument document)
    {
        DetachXamlInput(document);
        if (!_connections.Remove(document, out var connection))
            return;
        connection.Client.DidClose(document.Uri);
        connection.Dispose();
    }

    // The server has to have the latest text before it's told about the save: the whole text, so anything that ever
    // got it out of step with the editor is put right at the latest by saving.
    private void OnDocumentSaving(OpenDocument document) => ConnectionFor(document)?.Sync.Flush(wholeText: true);

    private void OnDocumentSaved(OpenDocument document)
        => ConnectionFor(document)?.Client.DidSave(document.Uri, document.Document.Text);

    // ---------------------------------------------------------------- diagnostics

    private void OnDiagnosticsPublished(string uri, IReadOnlyList<LspDiagnostic> diagnostics, int? version)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_documents.ByUri(uri) is { } document)
                ApplyDiagnostics(document, diagnostics, version);
        });
    }

    private void OnDiagnosticsRefreshNeeded(LspClient client)
    {
        foreach (var (document, connection) in _connections.ToArray())
            if (ReferenceEquals(connection.Client, client))
                PullDiagnosticsAsync(document).Forget();
    }

    private async Task PullDiagnosticsAsync(OpenDocument document)
    {
        if (ConnectionFor(document) is not { Client.SupportsPullDiagnostics: true } connection)
            return;

        connection.PullCts?.Cancel();
        var cancellation = connection.PullCts = new CancellationTokenSource();
        var version = connection.Sync.Version;

        try
        {
            var diagnostics = await connection.Client.PullDiagnosticsAsync(document.Uri, cancellation.Token);
            if (!cancellation.IsCancellationRequested)
                ApplyDiagnostics(document, diagnostics, version);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to pull diagnostics for '{document.Path}': {ex}");
        }
    }

    private void ApplyDiagnostics(OpenDocument document, IReadOnlyList<LspDiagnostic> diagnostics, int? version)
    {
        // Late (the user has typed since the server analysed): move each one through the edits made since, as
        // Visual Studio's tracking spans do, so squiggles keep up while typing; ones an edit touched are dropped
        // until the server's next answer. Without a version (or one too old) the text it was about is unknown:
        // wait for the server to publish again after it has seen the newer text.
        if (ConnectionFor(document)?.Sync is { } sync && (sync.HasPendingChanges || version is { } sent && sent != sync.Version))
        {
            if (version is not { } v || sync.History.ChangesSince(v) is not { } changes)
                return;
            diagnostics = MoveThrough(diagnostics, changes);
        }

        document.ApplyDiagnostics(diagnostics);
        _messenger.Send(new DiagnosticsChangedMessage(document));
    }

    private static List<LspDiagnostic> MoveThrough(IReadOnlyList<LspDiagnostic> diagnostics, IReadOnlyList<ContentChange> changes)
    {
        var moved = new List<LspDiagnostic>(diagnostics.Count);
        foreach (var d in diagnostics)
            if (TextChangeHistory.Map((d.StartLine, d.StartChar, d.EndLine, d.EndChar), changes) is { } range)
                moved.Add(d with
                {
                    StartLine = range.StartLine, StartChar = range.StartChar, EndLine = range.EndLine, EndChar = range.EndChar
                });
        return moved;
    }

    // ---------------------------------------------------------------- formatting

    /// <summary>Whether format-on-save should format this document (when format-on-save is on).</summary>
    public bool FormatsOnSave(OpenDocument document)
        => document.LanguageId == LanguageIds.Axaml
            ? _settings.Features.FormatXamlOnSave
            : ClientFor(document)?.SupportsDocumentFormatting == true;

    /// <summary>
    /// Formats the document: AXAML/XAML with the built-in XAML Styler, everything else through its
    /// language server. With <paramref name="reportUnchanged"/> false (format-on-save) it stays quiet
    /// unless something goes wrong.
    /// </summary>
    public async Task<bool> FormatDocumentAsync(OpenDocument document, bool reportUnchanged)
    {
        if (document.LanguageId == LanguageIds.Axaml)
            return FormatXaml(document, reportUnchanged);

        if (ConnectionFor(document) is not { Client: var client, Sync: var sync })
        {
            if (reportUnchanged)
                Status("Open a document with an active language server to format it.");
            return false;
        }

        if (!client.SupportsDocumentFormatting)
        {
            if (reportUnchanged)
                Status("The active language server does not support document formatting.");
            return false;
        }

        try
        {
            sync.Flush();
            var edits = await client.FormattingAsync(document.Uri, tabSize: document.Indentation.Size, insertSpaces: !document.Indentation.UseTabs);
            if (edits.Count == 0)
            {
                if (reportUnchanged)
                    Status("The language server returned no formatting changes.");
                return true;
            }

            ApplyTextEdits(document, edits.Select(edit => (edit.Range, edit.NewText)));
            if (reportUnchanged)
                Status("Document formatted. Review and save the changes.");
            return true;
        }
        catch (Exception ex)
        {
            Status($"Document formatting failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Format Selection (Ctrl+K, Ctrl+F): the whole lines from <paramref name="start"/> to <paramref name="end"/>
    /// (offsets), through the language server, in one undo step.
    /// </summary>
    public async Task FormatRangeAsync(OpenDocument document, int start, int end)
    {
        if (document.IsReadOnly)
            return;
        if (document.LanguageId == LanguageIds.Axaml)
        {
            Status("Format Selection works in C#; Format Document formats AXAML.");
            return;
        }
        if (ConnectionFor(document) is not { Client: var client, Sync: var sync })
        {
            Status("Open a document with an active language server to format it.");
            return;
        }
        if (!client.SupportsRangeFormatting)
        {
            Status("The active language server does not support Format Selection.");
            return;
        }

        var text = document.Document;
        var firstLine = text.GetLineByOffset(Math.Clamp(start, 0, text.TextLength));
        var lastLine = text.GetLineByOffset(Math.Clamp(end, 0, text.TextLength));
        // A selection ending at the start of a line (whole lines selected) doesn't take that line in.
        if (end > start && lastLine.Offset == end && lastLine.LineNumber > firstLine.LineNumber)
            lastLine = lastLine.PreviousLine;
        var range = new LspRange(firstLine.LineNumber - 1, 0, lastLine.LineNumber - 1, lastLine.Length);

        try
        {
            sync.Flush();
            var version = sync.Version;
            var edits = await client.RangeFormattingAsync(document.Uri, range, document.Indentation.Size, !document.Indentation.UseTabs);
            if (sync.HasPendingChanges || sync.Version != version)
                return;   // typed on meanwhile: the edits are for the older text
            if (edits.Count == 0)
            {
                Status("Nothing to format in the selection.");
                return;
            }
            ApplyTextEdits(document, edits.Select(edit => (edit.Range, edit.NewText)));
        }
        catch (Exception ex)
        {
            Status($"Format Selection failed: {ex.Message}");
        }
    }

    /// <summary>
    /// <paramref name="character"/> was just typed, leaving the caret at <paramref name="caret"/>: let the language
    /// server format what it completed ('}' its block, ';' its statement), as Visual Studio does, in one undo step
    /// of its own (so Ctrl+Z takes the formatting back and leaves the character). Quiet: nothing happens when the
    /// server doesn't do it for that character, has nothing to change, or the text changed while it was asked.
    /// </summary>
    public async Task FormatOnTypeAsync(OpenDocument document, int caret, string character)
    {
        if (document.IsReadOnly
            || ConnectionFor(document) is not { Client: var client, Sync: var sync }
            || !client.OnTypeFormattingTriggerCharacters.Contains(character))
            return;

        sync.Flush();
        var version = sync.Version;
        var location = document.Document.GetLocation(caret);
        try
        {
            var edits = await client.OnTypeFormattingAsync(
                document.Uri, location.Line - 1, location.Column - 1, character, tabSize: document.Indentation.Size, insertSpaces: !document.Indentation.UseTabs);

            // Typed on in the meantime: the edits are for the older text.
            if (edits.Count == 0 || sync.HasPendingChanges || sync.Version != version)
                return;
            ApplyTextEdits(document, edits.Select(edit => (edit.Range, edit.NewText)));
        }
        catch (Exception)
        {
            // Not worth interrupting the typing for: the text stays as typed, and Format Document still works.
        }
    }

    /// <summary>
    /// "///" typed above a C# member: Roslyn's doc comment skeleton (summary, a param per parameter, returns) goes in
    /// as one undo step, as in Visual Studio. Returns where the caret goes (inside the summary), or null when the
    /// server had nothing to add or the text changed while it was asked.
    /// </summary>
    public async Task<int?> DocCommentAsync(OpenDocument document, int caret)
    {
        if (document.IsReadOnly || ConnectionFor(document) is not { Client: var client, Sync: var sync })
            return null;
        sync.Flush();
        var version = sync.Version;
        var location = document.Document.GetLocation(caret);
        try
        {
            if (await client.OnAutoInsertAsync(document.Uri, location.Line - 1, location.Column - 1, "/", tabSize: document.Indentation.Size, insertSpaces: !document.Indentation.UseTabs)
                    is not { } insert
                || sync.HasPendingChanges || sync.Version != version)
                return null;
            var (text, caretInText) = insert.IsSnippet
                ? SnippetBody.Flatten(insert.Edit.NewText)
                : (insert.Edit.NewText, null);
            var start = document.OffsetOf(insert.Edit.Range.StartLine, insert.Edit.Range.StartChar);
            var end = document.OffsetOf(insert.Edit.Range.EndLine, insert.Edit.Range.EndChar);
            document.Document.Replace(start, end - start, text);   // one change, so one undo step
            return start + (caretInText ?? text.Length);
        }
        catch (Exception)
        {
            return null;   // the three slashes stay as typed
        }
    }

    /// <summary>
    /// AXAML's indent size: an .editorconfig's for the file, else Settings' AXAML indent size. Tabs only when the
    /// .editorconfig says so (what the file had is the styler's to tidy). A Settings.XamlStyler beats both.
    /// </summary>
    private int XamlIndentSize(OpenDocument document)
        => document.Indentation.Source == IndentSource.EditorConfig ? document.Indentation.Size : _settings.Features.XamlIndentSize;

    private static bool XamlUsesTabs(OpenDocument document)
        => document.Indentation is { Source: IndentSource.EditorConfig, UseTabs: true };

    /// <summary>XAML Styler formatting (no language server involved), applied as line edits in one undo step.</summary>
    private bool FormatXaml(OpenDocument document, bool reportUnchanged)
    {
        if (document.IsReadOnly)
        {
            if (reportUnchanged)
                Status("This document is read-only.");
            return false;
        }

        try
        {
            var text = document.Document.Text;
            var formatted = XamlFormatter.Format(text, document.Path, _workspaceRoot, XamlIndentSize(document), XamlUsesTabs(document));
            if (formatted == text)
            {
                if (reportUnchanged)
                    Status("The document is already formatted.");
                return true;
            }

            using (document.Document.RunUpdate())   // one undo step
            {
                // Back to front, so earlier offsets stay valid.
                var edits = XamlFormatter.LineEdits(text, formatted);
                for (var index = edits.Count - 1; index >= 0; index--)
                    document.Document.Replace(edits[index].Start, edits[index].Length, edits[index].NewText);
            }

            if (reportUnchanged)
                Status("Document formatted. Review and save the changes.");
            return true;
        }
        catch (XmlException ex)
        {
            Status($"Can't format: the XAML isn't well-formed ({ex.Message}).");
            return false;
        }
        catch (Exception ex)
        {
            Status($"Document formatting failed: {ex.Message}");
            return false;
        }
    }

    private static void ApplyTextEdits(
        OpenDocument document,
        IEnumerable<(LspRange Range, string NewText)> textEdits)
    {
        if (document.IsReadOnly)
            throw new InvalidOperationException($"Cannot edit read-only document '{document.Path}'.");

        var offsets = textEdits.Select(edit =>
        {
            var start = document.OffsetOf(edit.Range.StartLine, edit.Range.StartChar);
            var end = document.OffsetOf(edit.Range.EndLine, edit.Range.EndChar);
            if (end < start)
                throw new InvalidOperationException(
                    $"The language server returned an invalid edit range for '{document.Path}'.");
            return (Start: start, End: end, edit.NewText);
        }).OrderByDescending(edit => edit.Start).ToList();

        for (var index = 1; index < offsets.Count; index++)
            if (offsets[index - 1].Start < offsets[index].End)
                throw new InvalidOperationException(
                    $"The language server returned overlapping edits for '{document.Path}'.");

        using (document.Document.RunUpdate())   // one undo step for the whole format
        {
            foreach (var (start, end, newText) in offsets)
                document.Document.Replace(start, end - start, newText);
        }
    }

    private void Status(string text) => _messenger.Send(new StatusMessage(text));
}
