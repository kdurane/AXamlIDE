using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using AXamlIDE.Models;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Shell;

namespace AXamlIDE.Services.Languages;

/// <summary>
/// Open .axaml files are also opened on the C# server, so Avalonia's source generators see the text being edited,
/// not the last save: a new x:Name is a field in the code-behind straight away, as in Rider. Roslyn knows the
/// files as its projects' additional files and swaps in the text it's sent (and goes back to the file on disk at
/// didClose). Nothing else is asked of the C# server about these files: AXAML's own features stay with the XAML
/// engine, and <see cref="ConnectionFor"/> doesn't return these.
/// </summary>
public sealed partial class LanguageSessionService
{
    private readonly Dictionary<OpenDocument, DocumentConnection> _xamlInputs = [];

    /// <summary>
    /// An .axaml change has reached Roslyn: once edits pause, the open C# files' diagnostics are pulled again
    /// (the generated code they use may have changed).
    /// </summary>
    private readonly DispatcherTimer _xamlChanged = new() { Interval = TimeSpan.FromMilliseconds(600) };

    private bool IsXamlInput(OpenDocument document)
        => document.LanguageId == LanguageIds.Axaml && !document.IsReadOnly && _servers.Handles(LanguageIds.CSharp);

    private async Task AttachXamlInputAsync(OpenDocument document)
    {
        // Never in the middle of an edit: a document can open from inside one (a diff's first edit makes its text the
        // file's own document, from Changing), and didOpen would then send the text from before that edit while the
        // sync below, hooked too late for it, never sends the edit either. After the edit, didOpen has it.
        await Task.Yield();
        var generation = _servers.Generation;
        var client = await _servers.GetClientAsync(LanguageIds.CSharp);
        if (client is null || generation != _servers.Generation
                           || !_documents.Documents.Contains(document) || _xamlInputs.ContainsKey(document))
            return;

        // "xml": a language Roslyn doesn't treat as code (it matches the URI to the project's additional file).
        client.DidOpen(document.Uri, "xml", 1, document.Document.Text);
        var connection = new DocumentConnection(client, new DocumentSync(document.Document, client, document.Uri));
        _xamlInputs[document] = connection;
        connection.Sync.Flushed += () =>
        {
            _xamlChanged.Stop();
            _xamlChanged.Start();   // restart: once typing pauses
        };
        if (document.IsDirty)
            _xamlChanged.Start();   // reopened with unsaved edits (server restart): the C# files may need them
    }

    private void DetachXamlInput(OpenDocument document)
    {
        if (!_xamlInputs.Remove(document, out var connection))
            return;
        connection.Client.DidClose(document.Uri);   // back to the file on disk
        connection.Dispose();
        if (document.IsDirty)
            _xamlChanged.Start();   // closed without saving: the C# files go back to the saved markup
    }

    /// <summary>The servers are going: drop the links without telling them (they're being replaced).</summary>
    private void DetachXamlInputs()
    {
        foreach (var connection in _xamlInputs.Values)
            connection.Dispose();
        _xamlInputs.Clear();
    }

    private void OnXamlChangedTick(object? sender, EventArgs e)
    {
        _xamlChanged.Stop();
        foreach (var (document, connection) in _connections.ToArray())
            if (document.LanguageId == LanguageIds.CSharp && connection.Client.SupportsPullDiagnostics)
                PullDiagnosticsAsync(document).Forget();
    }
}
