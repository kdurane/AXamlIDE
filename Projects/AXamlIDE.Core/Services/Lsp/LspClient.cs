using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
// ReSharper disable SuggestVarOrType_SimpleTypes

namespace AXamlIDE.Services.Lsp;

public sealed class LspException(string message) : Exception(message);

/// <summary>
/// A small, dependency-free LSP client: JSON-RPC 2.0 over stdio with Content-Length
/// framing. One long-lived server process, one reader loop, one writer loop (a
/// channel, so notifications always go out in the order they were queued -
/// didChange ordering matters).
///
/// Split across files: this one (state, start-up handshake, document notifications, Dispose),
/// LspClient.Transport.cs, LspClient.Incoming.cs, LspClient.Requests.cs, LspClient.Parsing.cs.
/// </summary>
public sealed partial class LspClient : ILspSender, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    // A JsonElement is a struct, so it is written as `null` rather than being
    // skipped by WhenWritingNull - needed for "result": null responses.
    private static readonly JsonElement JsonNull = JsonElement.Parse("null");
    private static readonly JsonElement JsonEmptyArray = JsonElement.Parse("[]");

    private readonly Process _process;
    private readonly Stream _stdin;
    private readonly Stream _stdout;
    private readonly Channel<byte[]> _outbox =
        Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly CancellationTokenSource _cts = new();
    private int _nextId;
    private volatile bool _disposed;

    public bool SupportsIncrementalSync { get; private set; }
    public IReadOnlyList<string> CompletionTriggerCharacters { get; private set; } = [];
    /// <summary>The server's completionProvider.allCommitCharacters: what commits an item that doesn't list its own. Empty
    /// when the server didn't say.</summary>
    public IReadOnlyList<string> AllCommitCharacters { get; private set; } = [];
    public IReadOnlyList<string> SignatureHelpTriggerCharacters { get; private set; } = [];
    public IReadOnlyList<string> SignatureHelpRetriggerCharacters { get; private set; } = [];
    public bool SupportsDefinition { get; private set; }
    public bool SupportsReferences { get; private set; }
    public bool SupportsRename { get; private set; }
    public bool SupportsWorkspaceSymbols { get; private set; }
    public bool SupportsDocumentSymbols { get; private set; }
    public bool SupportsCodeActions { get; private set; }
    public bool SupportsCodeActionResolve { get; private set; }
    public bool SupportsDocumentFormatting { get; private set; }

    /// <summary>
    /// textDocument/onTypeFormatting's characters: typing one formats what it completes (Roslyn: '}' a block,
    /// ';' a statement, newline). Empty when the server doesn't do it.
    /// </summary>
    public IReadOnlySet<string> OnTypeFormattingTriggerCharacters { get; private set; } = new HashSet<string>();

    /// <summary>textDocument/codeLens: the "N references" lines above declarations.</summary>
    public bool SupportsCodeLens { get; private set; }

    /// <summary>completionItem/resolve: an item's documentation and extra edits (the using to add) on request.</summary>
    public bool SupportsCompletionResolve { get; private set; }

    /// <summary>textDocument/semanticTokens/range: what each name in some lines is (class, parameter, local...).</summary>
    public bool SupportsSemanticTokens { get; private set; }

    /// <summary>The token type names semantic tokens refer to by index (the server's legend).</summary>
    public IReadOnlyList<string> SemanticTokenTypes { get; private set; } = [];

    /// <summary>The modifier names semantic tokens' modifier bits stand for, lowest bit first.</summary>
    public IReadOnlyList<string> SemanticTokenModifiers { get; private set; } = [];

    /// <summary>textDocument/inlayHint: parameter names and inferred types shown in the code.</summary>
    public bool SupportsInlayHints { get; private set; }

    /// <summary>True if the server wants diagnostics pulled (textDocument/diagnostic) rather than pushing them.</summary>
    public bool SupportsPullDiagnostics { get; private set; }

    // Static capabilities only: Roslyn (checked 2026-12-12, 5.13) announces these in its initialize answer.
    public bool SupportsImplementation { get; private set; }
    public bool SupportsTypeDefinition { get; private set; }
    public bool SupportsDocumentHighlight { get; private set; }
    public bool SupportsRangeFormatting { get; private set; }
    public bool SupportsSelectionRange { get; private set; }
    public bool SupportsCallHierarchy { get; private set; }
    public bool SupportsTypeHierarchy { get; private set; }
    /// <summary>textDocument/prepareRename: whether the caret is on something renameable, before asking for a name.</summary>
    public bool SupportsPrepareRename { get; private set; }

    // Pull-diagnostic identifiers: the one in the static capability plus any registered dynamically.
    // Locked on itself; usually empty or one entry.
    private readonly List<string> _diagnosticIdentifiers = [];
    // The ones that also answer workspace/diagnostic (Roslyn: "WorkspaceDocumentsAndProject"...). Locked on _diagnosticIdentifiers.
    private readonly List<string> _workspaceDiagnosticIdentifiers = [];
    private readonly HashSet<string> _dynamicCapabilities = [with(StringComparer.Ordinal)];
    private bool _staticDefinition;
    private bool _staticReferences;
    private bool _staticRename;
    private bool _staticWorkspaceSymbols;
    private bool _staticDocumentSymbols;
    private bool _staticCodeActions;
    private bool _staticCodeActionResolve;
    private bool _dynamicCodeActionResolve;
    private bool _staticDocumentFormatting;
    private bool _staticCodeLens;

    // Work-done progress per token, for the status bar. Locked on itself.
    private readonly Dictionary<string, (string Title, string? Message)> _progress = [];

    // Requests waiting for partial results ($/progress with a partialResultToken we sent), by token (its raw JSON).
    private readonly ConcurrentDictionary<string, Action<JsonElement>> _partialResults = new();
    private int _nextPartialResultToken;

    // The last few server log lines, so a server that dies during startup can say why.
    private readonly Queue<string> _recentLog = new();
    public string RecentLog { get { lock (_recentLog) return string.Join(" | ", _recentLog); } }

    /// <summary>Raised on a background thread: (uri, diagnostics, version if the server sent one).</summary>
    public event Action<string, IReadOnlyList<LspDiagnostic>, int?>? DiagnosticsPublished;
    public event Action<string>? ServerLog;
    public event Action? Exited;

    /// <summary>The server finished loading its projects (Roslyn's workspace/projectInitializationComplete). Background thread.</summary>
    public event Action? ProjectInitializationComplete;

    /// <summary>The server wants open documents' diagnostics re-pulled. Background thread.</summary>
    public event Action? DiagnosticRefreshRequested;

    /// <summary>The server's code lenses changed (e.g. references in another file): ask again. Background thread.</summary>
    public event Action? CodeLensRefreshRequested;

    /// <summary>The server's semantic tokens changed (its projects loaded, another file changed): ask again. Background thread.</summary>
    public event Action? SemanticTokensRefreshRequested;

    /// <summary>The server's inlay hints changed: ask again. Background thread.</summary>
    public event Action? InlayHintsRefreshRequested;

    /// <summary>
    /// The server has just been given its options (workspace/configuration), at start-up or after
    /// <see cref="DidChangeConfiguration"/>. Roslyn doesn't say when that changes its inlay hints, so ask again on this.
    /// Background thread.
    /// </summary>
    public event Action? ConfigurationAnswered;
    public Func<JsonElement, Task<bool>>? WorkspaceEditHandler { get; set; }

    /// <summary>Answers the server's workspace/configuration questions by section name (see <see cref="LspServerConfig.Settings"/>).</summary>
    private readonly Func<string, object?>? _settings;

    /// <summary>Current work-done progress text ("Loading projects: ..."), or null when idle. Background thread.</summary>
    public event Action<string?>? Progress;

    private LspClient(Process process, Func<string, object?>? settings)
    {
        _process = process;
        _settings = settings;
        _stdin = process.StandardInput.BaseStream;
        _stdout = new BufferedStream(process.StandardOutput.BaseStream);

        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => { if (!_disposed) Exited?.Invoke(); };

        // Drain stderr so a chatty server can never fill the pipe and hang.
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) Log(e.Data); };
        process.BeginErrorReadLine();

        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(WriteLoopAsync);
    }

    private void Log(string line)
    {
        lock (_recentLog)
        {
            _recentLog.Enqueue(line);
            while (_recentLog.Count > 8) _recentLog.Dequeue();
        }

        ServerLog?.Invoke(line);
    }

    /// <param name="settings">Answers the server's workspace/configuration questions (it may ask straight after initialize).</param>
    /// <param name="environment">Extra environment variables for the server's process.</param>
    public static async Task<LspClient> StartAsync(
        string command, IEnumerable<string> args, string rootPath, Func<string, object?>? settings = null,
        IReadOnlyDictionary<string, string>? environment = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(command)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = rootPath
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) psi.Environment[name] = value;

        var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Couldn't start '{command}'.");

        var client = new LspClient(process, settings);
        try
        {
            await client.InitializeAsync(rootPath, ct);
            return client;
        }
        catch (Exception ex)
        {
            var log = client.RecentLog;
            client.Dispose();

            if (log.Length > 0)
                throw new InvalidOperationException($"{ex.Message} [{log}]", ex);
            throw;
        }
    }

    // ---------------------------------------------------------------- handshake

    private readonly string[] _hoverContext = ["markdown", "plaintext"];

    private readonly string[] _codeActions =
    [
        "", "quickfix", "refactor", "refactor.extract", "refactor.inline",
        "refactor.rewrite", "source", "source.organizeImports", "source.fixAll"
    ];

    private readonly string[] _supports = ["edit", "command"];

    private readonly object _diagnosticTags = new { valueSet = new[] { LspDiagnosticTag.Unnecessary } };

    // What may be left out of completion items until they're resolved: the server fills it in for the one picked.
    private readonly string[] _completionResolve = ["documentation", "detail", "additionalTextEdits", "command", "textEdit"];

    private readonly string[] _relativeTokens = ["relative"];

    private async Task InitializeAsync(string rootPath, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));

        var rootUri = new Uri(rootPath).AbsoluteUri;

        var result = await RequestAsync("initialize", new
        {
            processId = Environment.ProcessId,
            clientInfo = new { name = "AXamlIDE", version = "0.1" },
            rootUri,
            workspaceFolders = new[] { new { uri = rootUri, name = Path.GetFileName(rootPath) } },
            capabilities = new
            {
                workspace = new
                {
                    workspaceFolders = true,
                    configuration = true,
                    diagnostics = new { refreshSupport = true },
                    codeLens = new { refreshSupport = true },
                    semanticTokens = new { refreshSupport = true },
                    inlayHint = new { refreshSupport = true },
                    applyEdit = true,
                    workspaceEdit = new
                    {
                        documentChanges = true,
                        // Creating files: GlobalSuppressions.cs, .editorconfig ("Suppress or configure issues")
                        resourceOperations = new[] { "create" },
                        failureHandling = "abort"
                    }
                },
                window = new { workDoneProgress = true },
                textDocument = new
                {
                    synchronization = new { dynamicRegistration = false, didSave = true },
                    // Nested symbols with their whole ranges (a class around its members), not a flat list of names:
                    // the navigation bar needs to know which member the caret is in.
                    documentSymbol = new { hierarchicalDocumentSymbolSupport = true },
                    // tagSupport: we draw Unnecessary code faded (an unused using), see UnnecessaryCodeColorizer.
                    publishDiagnostics = new { versionSupport = true, tagSupport = _diagnosticTags },
                    diagnostic = new { dynamicRegistration = true, relatedDocumentSupport = false, tagSupport = _diagnosticTags },
                    codeAction = new
                    {
                        dynamicRegistration = true,
                        codeActionLiteralSupport = new
                        {
                            codeActionKind = new
                            {
                                valueSet = _codeActions
                            }
                        },
                        resolveSupport = new { properties = _supports }
                    },
                    hover = new { contentFormat = _hoverContext },
                    codeLens = new { dynamicRegistration = true },
                    onTypeFormatting = new { dynamicRegistration = false },
                    completion = new
                    {
                        completionItem = new
                        {
                            snippetSupport = false,
                            commitCharactersSupport = true,
                            labelDetailsSupport = true,
                            resolveSupport = new { properties = _completionResolve }
                        }
                    },
                    // Ranges only: we ask about the lines on screen. The types and modifiers we know are whatever the
                    // server's legend says (none listed here); syntax colouring stays TextMate's.
                    semanticTokens = new
                    {
                        requests = new { range = true, full = false },
                        tokenTypes = Array.Empty<string>(),
                        tokenModifiers = Array.Empty<string>(),
                        formats = _relativeTokens,
                        augmentsSyntaxTokens = true
                    },
                    inlayHint = new { },
                    implementation = new { linkSupport = true },
                    typeDefinition = new { linkSupport = true },
                    documentHighlight = new { },
                    rangeFormatting = new { },
                    selectionRange = new { },
                    callHierarchy = new { },
                    typeHierarchy = new { },
                    rename = new { prepareSupport = true },
                    signatureHelp = new
                    {
                        dynamicRegistration = false,
                        contextSupport = true,
                        signatureInformation = new
                        {
                            documentationFormat = _hoverContext,
                            activeParameterSupport = true,
                            parameterInformation = new { labelOffsetSupport = true }
                        }
                    }
                }
            }
        }, timeout.Token);

        if (result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("capabilities", out var caps))
        {
            if (caps.TryGetProperty("textDocumentSync", out var sync))
            {
                // Either a bare number, or { openClose, change, save }.
                var kind = sync.ValueKind switch
                {
                    JsonValueKind.Number => sync.GetInt32(),
                    JsonValueKind.Object when sync.TryGetProperty("change", out var c)
                                              && c.ValueKind == JsonValueKind.Number => c.GetInt32(),
                    _ => 1
                };
                SupportsIncrementalSync = kind == 2;
            }

            if (caps.TryGetProperty("completionProvider", out var comp)
                && comp.TryGetProperty("triggerCharacters", out var trig)
                && trig.ValueKind == JsonValueKind.Array)
            {
                CompletionTriggerCharacters =
                [.. trig.EnumerateArray().Select(t => t.GetString() ?? "").Where(t => t.Length > 0)];
            }
            if (comp.ValueKind == JsonValueKind.Object)
                AllCommitCharacters = ReadStringArray(comp, "allCommitCharacters");
            SupportsCompletionResolve = comp.ValueKind == JsonValueKind.Object
                                        && comp.TryGetProperty("resolveProvider", out var completionResolve)
                                        && completionResolve.ValueKind == JsonValueKind.True;

            // { legend: { tokenTypes, tokenModifiers }, range, full }
            if (caps.TryGetProperty("semanticTokensProvider", out var semanticTokens)
                && semanticTokens.ValueKind == JsonValueKind.Object
                && semanticTokens.TryGetProperty("legend", out var legend)
                && HasProvider(semanticTokens, "range"))
            {
                SemanticTokenTypes = ReadStringArray(legend, "tokenTypes");
                SemanticTokenModifiers = ReadStringArray(legend, "tokenModifiers");
                SupportsSemanticTokens = SemanticTokenTypes.Count > 0;
            }

            SupportsInlayHints = HasProvider(caps, "inlayHintProvider");

            if (caps.TryGetProperty("signatureHelpProvider", out var signatureHelp)
                && signatureHelp.ValueKind == JsonValueKind.Object)
            {
                SignatureHelpTriggerCharacters = ReadStringArray(signatureHelp, "triggerCharacters");
                SignatureHelpRetriggerCharacters = ReadStringArray(signatureHelp, "retriggerCharacters");
            }

            _staticDefinition = HasProvider(caps, "definitionProvider");
            _staticReferences = HasProvider(caps, "referencesProvider");
            _staticRename = HasProvider(caps, "renameProvider");
            _staticWorkspaceSymbols = HasProvider(caps, "workspaceSymbolProvider");
            _staticDocumentSymbols = HasProvider(caps, "documentSymbolProvider");
            _staticCodeActions = HasProvider(caps, "codeActionProvider");
            _staticCodeActionResolve = caps.TryGetProperty("codeActionProvider", out var codeActionProvider)
                                       && codeActionProvider.ValueKind == JsonValueKind.Object
                                       && codeActionProvider.TryGetProperty("resolveProvider", out var resolveProvider)
                                       && resolveProvider.ValueKind == JsonValueKind.True;
            _staticDocumentFormatting = HasProvider(caps, "documentFormattingProvider");
            _staticCodeLens = HasProvider(caps, "codeLensProvider");
            SupportsImplementation = HasProvider(caps, "implementationProvider");
            SupportsTypeDefinition = HasProvider(caps, "typeDefinitionProvider");
            SupportsDocumentHighlight = HasProvider(caps, "documentHighlightProvider");
            SupportsRangeFormatting = HasProvider(caps, "documentRangeFormattingProvider");
            SupportsSelectionRange = HasProvider(caps, "selectionRangeProvider");
            SupportsCallHierarchy = HasProvider(caps, "callHierarchyProvider");
            SupportsTypeHierarchy = HasProvider(caps, "typeHierarchyProvider");
            SupportsPrepareRename = caps.TryGetProperty("renameProvider", out var renameProvider)
                                    && renameProvider.ValueKind == JsonValueKind.Object
                                    && renameProvider.TryGetProperty("prepareProvider", out var prepare)
                                    && prepare.ValueKind == JsonValueKind.True;
            OnTypeFormattingTriggerCharacters = OnTypeFormattingTriggers(caps);
            SupportsDefinition = _staticDefinition || _dynamicCapabilities.Contains("textDocument/definition");
            SupportsReferences = _staticReferences || _dynamicCapabilities.Contains("textDocument/references");
            SupportsRename = _staticRename || _dynamicCapabilities.Contains("textDocument/rename");
            SupportsWorkspaceSymbols = _staticWorkspaceSymbols || _dynamicCapabilities.Contains("workspace/symbol");
            SupportsDocumentSymbols = _staticDocumentSymbols || _dynamicCapabilities.Contains("textDocument/documentSymbol");
            SupportsCodeActions = _staticCodeActions || _dynamicCapabilities.Contains("textDocument/codeAction");
            SupportsCodeActionResolve = _staticCodeActionResolve || _dynamicCodeActionResolve;
            SupportsDocumentFormatting = _staticDocumentFormatting
                                         || _dynamicCapabilities.Contains("textDocument/formatting");
            SupportsCodeLens = _staticCodeLens || _dynamicCapabilities.Contains("textDocument/codeLens");

            // DiagnosticOptions: its mere presence means the server supports pulling.
            if (caps.TryGetProperty("diagnosticProvider", out var diag)
                && diag.ValueKind is not (JsonValueKind.False or JsonValueKind.Null))
            {
                SupportsPullDiagnostics = true;
                if (diag.ValueKind == JsonValueKind.Object)
                    AddDiagnosticIdentifier(diag);
            }
        }

        Notify("initialized", new { });
    }

    // ---------------------------------------------------------- notifications

    public void DidOpen(string uri, string languageId, int version, string text)
        => Notify("textDocument/didOpen", new { textDocument = new { uri, languageId, version, text } });

    public void DidChange(string uri, int version, IReadOnlyList<ContentChange> changes)
        => Notify("textDocument/didChange", new
        {
            textDocument = new { uri, version },
            contentChanges = changes.Select(c => new
            {
                range = new
                {
                    start = new { line = c.StartLine, character = c.StartChar },
                    end = new { line = c.EndLine, character = c.EndChar }
                },
                text = c.Text
            }).ToArray()
        });

    public void DidChangeFull(string uri, int version, string text)
        => Notify("textDocument/didChange", new
        {
            textDocument = new { uri, version },
            contentChanges = new[] { new { text } }
        });

    public void DidSave(string uri, string? text = null)
        => Notify("textDocument/didSave", new { textDocument = new { uri }, text });

    public void DidClose(string uri)
        => Notify("textDocument/didClose", new { textDocument = new { uri } });

    /// <summary>
    /// Roslyn: run the source generators again for the text as it is now. Roslyn otherwise only reruns them when a
    /// file is saved, so what [ObservableProperty] and [RelayCommand] generate (Title, SaveCommand, OnTitleChanged)
    /// is missing from completion until then. Unchanged generator inputs are reused, so it's cheap when nothing moved.
    /// </summary>
    public void RefreshSourceGenerators()
        => Notify("workspace/_roslyn_refreshSourceGenerators", new { forceRegeneration = false });

    /// <summary>
    /// Roslyn: open a closed file with the text it has on disk and close it again. Nothing in it changes, but Roslyn
    /// counts it as a change, which matters twice for Run Code Analysis: Roslyn holds every workspace/diagnostic request
    /// (even one with no result ids) until a document it tracks changes, and a changed option doesn't count; and it
    /// keeps each project's answer until the project changes, even if the analysis scope has widened since.
    /// </summary>
    public void TouchClosedDocument(string uri, string text)
    {
        DidOpen(uri, "csharp", 1, text);
        DidClose(uri);
    }

    /// <summary>The settings changed: the server asks for the ones it uses again (workspace/configuration).</summary>
    public void DidChangeConfiguration()
        => Notify("workspace/didChangeConfiguration", new { settings = (object?)null });

    // --------------------------------------------------------------- cleanup

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _outbox.Writer.TryComplete();
        _cts.Cancel();

        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); }
        catch (Exception) { /* already gone */ }

        _process.Dispose();
    }

}
