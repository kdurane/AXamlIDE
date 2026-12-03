using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AXamlIDE.Services.Lsp;

/// <summary>Feature requests to the server (diagnostics, hover, completion, navigation, symbols, rename, code actions, formatting, commands).</summary>
public sealed partial class LspClient
{
    /// <summary>
    /// Pull the document's diagnostics (textDocument/diagnostic). One request per registered
    /// identifier, merged. Always asks for a full report: we never send a previousResultId.
    /// </summary>
    public async Task<IReadOnlyList<LspDiagnostic>> PullDiagnosticsAsync(string uri, CancellationToken ct = default)
    {
        string?[] identifiers;
        lock (_diagnosticIdentifiers)
            identifiers = _diagnosticIdentifiers.Count > 0 ? [.. _diagnosticIdentifiers] : [null];

        var reports = await Task.WhenAll(identifiers.Select(id => PullOneAsync(uri, id, ct)));
        return [.. reports.SelectMany(r => r)];
    }

    private async Task<IReadOnlyList<LspDiagnostic>> PullOneAsync(string uri, string? identifier, CancellationToken ct)
    {
        var result = await RequestAsync("textDocument/diagnostic", new
        {
            textDocument = new { uri },
            identifier
        }, ct);

        if (result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("items", out var items)
            || items.ValueKind != JsonValueKind.Array)
            return [];

        return [.. items.EnumerateArray().Select(ParseDiagnostic)];
    }

    /// <summary>The identifiers that answer workspace/diagnostic (empty if the server can't analyse the whole workspace).</summary>
    public IReadOnlyList<string> WorkspaceDiagnosticIdentifiers
    {
        get
        {
            lock (_diagnosticIdentifiers)
                return [.. _workspaceDiagnosticIdentifiers];
        }
    }

    /// <summary>
    /// Every file's diagnostics (workspace/diagnostic), for one identifier. Pass back the result ids of the last
    /// answer: files that haven't changed then come back as unchanged. The server may hold the request open until
    /// something does change (a "long poll"), so this can take minutes; cancel it to stop waiting.
    /// <para>With <paramref name="partial"/>, the server may send the reports in batches as it checks the files
    /// (LSP partial results); each batch goes to it, on the reading thread, and the returned list holds only what
    /// came with the final answer (often nothing). Without it, the whole answer comes at the end.</para>
    /// </summary>
    public async Task<IReadOnlyList<LspWorkspaceDiagnosticReport>> WorkspaceDiagnosticsAsync(
        string identifier, IReadOnlyDictionary<string, string> previousResultIds, CancellationToken ct,
        Action<IReadOnlyList<LspWorkspaceDiagnosticReport>>? partial = null)
    {
        var previous = previousResultIds.Select(pair => new { uri = pair.Key, value = pair.Value }).ToArray();
        if (partial is null)
            return ParseWorkspaceReports(await RequestAsync("workspace/diagnostic", new { identifier, previousResultIds = previous }, ct));

        var token = $"axamlide-partial-{Interlocked.Increment(ref _nextPartialResultToken)}";
        var key = JsonSerializer.Serialize(token);   // as HandleProgress sees it: the raw JSON
        _partialResults[key] = value =>
        {
            if (ParseWorkspaceReports(value) is { Count: > 0 } reports)
                partial(reports);
        };
        try
        {
            return ParseWorkspaceReports(await RequestAsync("workspace/diagnostic", new
            {
                identifier,
                previousResultIds = previous,
                partialResultToken = token
            }, ct));
        }
        finally
        {
            _partialResults.TryRemove(key, out _);
        }
    }

    /// <summary>The reports in a workspace/diagnostic answer or partial result (both are <c>{ items: [...] }</c>).</summary>
    private static List<LspWorkspaceDiagnosticReport> ParseWorkspaceReports(JsonElement result)
    {
        var reports = new List<LspWorkspaceDiagnosticReport>();
        if (result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("items", out var items)
            || items.ValueKind != JsonValueKind.Array)
            return reports;

        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Str(item, "uri") is not { } uri)
                continue;
            var unchanged = Str(item, "kind") == "unchanged";
            var diagnostics = !unchanged && item.TryGetProperty("items", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(ParseDiagnostic).ToList()
                : [];
            reports.Add(new LspWorkspaceDiagnosticReport(uri, Str(item, "resultId"), unchanged, diagnostics));
        }
        return reports;
    }

    // ------------------------------------------------------- hover / completion

    public async Task<LspHover?> HoverAsync(string uri, int line, int character, CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/hover", new
        {
            textDocument = new { uri },
            position = new { line, character }
        }, ct);

        if (result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("contents", out var contents))
            return null;

        var (content, isMarkdown) = ReadHoverMarkup(contents);
        content = content.Trim();

        if (content.Length == 0)
            return null;

        LspRange? range = result.TryGetProperty("range", out var r) && r.ValueKind == JsonValueKind.Object
            ? ParseRange(r)
            : null;

        return new LspHover(content, range, isMarkdown);
    }

    public async Task<LspCompletionList> CompletionAsync(
        string uri, int line, int character, string? triggerCharacter, CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/completion", new
        {
            textDocument = new { uri },
            position = new { line, character },
            // 1 = invoked, 2 = trigger character
            context = new
            {
                triggerKind = triggerCharacter is null ? 1 : 2,
                triggerCharacter
            }
        }, ct);

        // Either CompletionItem[] or { isIncomplete, items }.
        JsonElement items = result.ValueKind switch
        {
            JsonValueKind.Array => result,
            JsonValueKind.Object when result.TryGetProperty("items", out var it) => it,
            _ => default
        };
        var isIncomplete = result.ValueKind == JsonValueKind.Object
                           && result.TryGetProperty("isIncomplete", out var incomplete)
                           && incomplete.ValueKind == JsonValueKind.True;

        var suggestionMode = result.ValueKind == JsonValueKind.Object
                             && result.TryGetProperty("_vs_suggestionMode", out var suggestion)
                             && suggestion.ValueKind == JsonValueKind.True;

        if (items.ValueKind != JsonValueKind.Array) return new LspCompletionList([], isIncomplete, suggestionMode);

        return new LspCompletionList([.. items.EnumerateArray().Select(ParseCompletionItem)], isIncomplete, suggestionMode);
    }

    /// <summary>
    /// Fill in a completion item (completionItem/resolve): its documentation, and the edits it makes elsewhere (the
    /// using for a type from another namespace). The item unchanged if the server can't resolve it.
    /// </summary>
    public async Task<LspCompletionItem> ResolveCompletionAsync(LspCompletionItem item, CancellationToken ct = default)
    {
        if (!SupportsCompletionResolve || item.Raw is not { } raw)
            return item;
        var result = await RequestAsync("completionItem/resolve", raw, ct);
        return result.ValueKind == JsonValueKind.Object && result.TryGetProperty("label", out _)
            ? ParseCompletionItem(result)
            : item;
    }

    /// <summary>
    /// The semantic tokens in a range: what each name there is (class, parameter, local...), per
    /// <see cref="SemanticTokenTypes"/>. The range has to be inside the document (Roslyn refuses a line past its end).
    /// </summary>
    public async Task<IReadOnlyList<LspSemanticToken>> SemanticTokensAsync(
        string uri, LspRange range, CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/semanticTokens/range", new
        {
            textDocument = new { uri },
            range = ToLspRange(range)
        }, ct);
        if (result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array)
            return [];

        var numbers = new int[data.GetArrayLength()];
        var index = 0;
        foreach (var number in data.EnumerateArray())
            numbers[index++] = number.GetInt32();
        return SemanticTokens.Decode(numbers, SemanticTokenTypes);
    }

    /// <summary>The inlay hints in a range (inside the document, as for <see cref="SemanticTokensAsync"/>).</summary>
    public async Task<IReadOnlyList<LspInlayHint>> InlayHintsAsync(
        string uri, LspRange range, CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/inlayHint", new
        {
            textDocument = new { uri },
            range = ToLspRange(range)
        }, ct);
        return result.ValueKind == JsonValueKind.Array
            ? [.. result.EnumerateArray().Select(ParseInlayHint).OfType<LspInlayHint>()]
            : [];
    }

    public async Task<LspSignatureHelp?> SignatureHelpAsync(
        string uri,
        int line,
        int character,
        string? triggerCharacter,
        bool isRetrigger = false,
        CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/signatureHelp", new
        {
            textDocument = new { uri },
            position = new { line, character },
            context = new
            {
                triggerKind = isRetrigger ? 3 : triggerCharacter is null ? 1 : 2,
                triggerCharacter,
                isRetrigger
            }
        }, ct);

        if (result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("signatures", out var signatures)
            || signatures.ValueKind != JsonValueKind.Array)
            return null;

        var items = signatures.EnumerateArray().Select(ParseSignatureInformation).ToArray();
        if (items.Length == 0)
            return null;

        var activeSignature = result.TryGetProperty("activeSignature", out var signatureIndex)
                              && signatureIndex.ValueKind == JsonValueKind.Number
            ? Math.Clamp(signatureIndex.GetInt32(), 0, items.Length - 1)
            : 0;
        int? activeParameter = result.TryGetProperty("activeParameter", out var parameterIndex)
                               && parameterIndex.ValueKind == JsonValueKind.Number
            ? parameterIndex.GetInt32()
            : null;

        return new LspSignatureHelp(items, activeSignature, activeParameter);
    }

    public async Task<IReadOnlyList<LspLocation>> DefinitionAsync(
        string uri, int line, int character, CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/definition", new
        {
            textDocument = new { uri },
            position = new { line, character }
        }, ct);
        return ParseLocations(result);
    }

    /// <param name="includeDeclaration">False for usages only (the code lens list), as Visual Studio shows them.</param>
    public async Task<IReadOnlyList<LspLocation>> ReferencesAsync(
        string uri, int line, int character, CancellationToken ct = default, bool includeDeclaration = true)
    {
        var result = await RequestAsync("textDocument/references", new
        {
            textDocument = new { uri },
            position = new { line, character },
            context = new { includeDeclaration }
        }, ct);
        return ParseLocations(result);
    }

    /// <summary>The document's code lenses (often unresolved: no title yet; see <see cref="ResolveCodeLensAsync"/>).</summary>
    public async Task<IReadOnlyList<LspCodeLens>> CodeLensAsync(string uri, CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/codeLens", new { textDocument = new { uri } }, ct);
        return result.ValueKind == JsonValueKind.Array
            ? [.. result.EnumerateArray().Where(lens => lens.TryGetProperty("range", out _)).Select(ParseCodeLens)]
            : [];
    }

    /// <summary>Fill in a lens's title ("3 references"); the lens unchanged if the server has nothing to add.</summary>
    public async Task<LspCodeLens> ResolveCodeLensAsync(LspCodeLens lens, CancellationToken ct = default)
    {
        if (lens.Title is not null)
            return lens;
        var result = await RequestAsync("codeLens/resolve", lens.Raw, ct);
        return result.ValueKind == JsonValueKind.Object && result.TryGetProperty("range", out _) ? ParseCodeLens(result) : lens;
    }

    private static LspCodeLens ParseCodeLens(JsonElement lens)
        => new(
            ParseRange(lens.GetProperty("range")),
            lens.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.Object ? Str(command, "title") : null,
            lens.Clone());

    /// <summary>
    /// The text of a source-generated document (a roslyn-source-generated:// URI, see
    /// <see cref="LspHelpers.IsSourceGenerated"/>): LSP 3.18's workspace/textDocumentContent, which Roslyn answers
    /// (older Roslyn builds had their own sourceGeneratedDocument/_roslyn_getText). Null if unknown.
    /// </summary>
    public async Task<string?> SourceGeneratedTextAsync(string uri, CancellationToken ct = default)
    {
        JsonElement result;
        try
        {
            result = await RequestAsync("workspace/textDocumentContent", new { uri }, ct);
        }
        catch (LspException)
        {
            result = await RequestAsync("sourceGeneratedDocument/_roslyn_getText", new { textDocument = new { uri } }, ct);
        }
        return result.ValueKind == JsonValueKind.Object ? Str(result, "text") : null;
    }

    public async Task<IReadOnlyList<LspLocation>> WorkspaceSymbolsAsync(
        string query, CancellationToken ct = default)
    {
        var result = await RequestAsync("workspace/symbol", new { query }, ct);
        if (result.ValueKind != JsonValueKind.Array)
            return [];

        return [.. result.EnumerateArray().Select(symbol =>
              {
                  var location = symbol.TryGetProperty("location", out var loc) ? loc : default;
                  return new LspLocation(
                      location.ValueKind == JsonValueKind.Object ? Str(location, "uri") ?? "" : "",
                      location.ValueKind == JsonValueKind.Object && location.TryGetProperty("range", out var range)
                          ? ParseRange(range)
                          : new LspRange(0, 0, 0, 0),
                      Str(symbol, "name"),
                      Str(symbol, "containerName"),
                      symbol.TryGetProperty("kind", out var kind) && kind.TryGetInt32(out var k) ? k : 0);
              }).Where(location => location.Uri.Length > 0)];
    }

    public async Task<IReadOnlyList<LspDocumentSymbol>> DocumentSymbolsAsync(
        string uri, CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/documentSymbol", new
        {
            textDocument = new { uri }
        }, ct);
        if (result.ValueKind != JsonValueKind.Array)
            return [];

        var symbols = new List<LspDocumentSymbol>();
        foreach (var symbol in result.EnumerateArray())
            ParseDocumentSymbol(symbol, null, symbols);
        return symbols;
    }

    private static void ParseDocumentSymbol(
        JsonElement symbol,
        string? containerName,
        ICollection<LspDocumentSymbol> symbols)
    {
        if (symbol.ValueKind != JsonValueKind.Object)
            return;

        var name = Str(symbol, "name");
        if (string.IsNullOrWhiteSpace(name))
            return;

        var kind = symbol.TryGetProperty("kind", out var kindElement)
                   && kindElement.ValueKind == JsonValueKind.Number
            ? kindElement.GetInt32()
            : 0;
        LspRange? range = null;
        LspRange? selectionRange = null;
        if (symbol.TryGetProperty("range", out var rangeElement)
            && rangeElement.ValueKind == JsonValueKind.Object)
            range = ParseRange(rangeElement);
        if (symbol.TryGetProperty("selectionRange", out var selectionElement)
            && selectionElement.ValueKind == JsonValueKind.Object)
            selectionRange = ParseRange(selectionElement);

        if (range is null
            && symbol.TryGetProperty("location", out var location)
            && location.ValueKind == JsonValueKind.Object
            && location.TryGetProperty("range", out var symbolInformationRange))
        {
            range = ParseRange(symbolInformationRange);
            selectionRange = range;
        }

        if (range is { } symbolRange)
        {
            symbols.Add(new LspDocumentSymbol(
                name,
                kind,
                symbolRange,
                selectionRange ?? symbolRange,
                Str(symbol, "containerName") ?? containerName));
        }

        var childContainerName = containerName is null ? name : $"{containerName}.{name}";
        if (!symbol.TryGetProperty("children", out var children)
            || children.ValueKind != JsonValueKind.Array) return;
        foreach (var child in children.EnumerateArray())
            ParseDocumentSymbol(child, childContainerName, symbols);
    }

    public Task<JsonElement> RenameAsync(
        string uri, int line, int character, string newName, CancellationToken ct = default)
        => RequestAsync("textDocument/rename", new
        {
            textDocument = new { uri },
            position = new { line, character },
            newName
        }, ct);

    public async Task<IReadOnlyList<LspCodeAction>> CodeActionsAsync(
        string uri,
        LspRange range,
        IReadOnlyList<LspDiagnostic> diagnostics,
        CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/codeAction", new
        {
            textDocument = new { uri },
            range = ToLspRange(range),
            context = new
            {
                diagnostics = diagnostics.Select(diagnostic => diagnostic.Raw
                    ?? JsonSerializer.SerializeToElement(new
                    {
                        range = ToLspRange(new LspRange(
                            diagnostic.StartLine, diagnostic.StartChar,
                            diagnostic.EndLine, diagnostic.EndChar)),
                        severity = diagnostic.Severity,
                        message = diagnostic.Message
                    })).ToArray()
            }
        }, ct);

        if (result.ValueKind != JsonValueKind.Array)
            return [];

        return [.. result.EnumerateArray().Select(ParseCodeAction)
                  .Where(action => action is not null).Select(action => action!)];
    }

    public async Task<LspCodeAction> ResolveCodeActionAsync(LspCodeAction action, CancellationToken ct = default)
    {
        var result = await RequestAsync("codeAction/resolve", action.Raw, ct);
        return ParseCodeAction(result)
               ?? throw new LspException($"The language server returned an invalid resolved action for '{action.Title}'.");
    }

    public async Task<IReadOnlyList<LspTextEdit>> FormattingAsync(
        string uri,
        int tabSize,
        bool insertSpaces,
        CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/formatting", new
        {
            textDocument = new { uri },
            options = new { tabSize, insertSpaces }
        }, ct);
        return ParseTextEdits(result);
    }

    /// <summary>
    /// textDocument/onTypeFormatting: <paramref name="character"/> was just typed, leaving the caret at
    /// <paramref name="line"/>/<paramref name="column"/>. The edits format only what it completed (a block, a statement).
    /// </summary>
    public async Task<IReadOnlyList<LspTextEdit>> OnTypeFormattingAsync(
        string uri,
        int line,
        int column,
        string character,
        int tabSize,
        bool insertSpaces,
        CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/onTypeFormatting", new
        {
            textDocument = new { uri },
            position = new { line, character = column },
            ch = character,
            options = new { tabSize, insertSpaces }
        }, ct);
        return ParseTextEdits(result);
    }

    /// <summary>
    /// Roslyn's textDocument/_vs_onAutoInsert (Visual Studio's, also used by VS Code's C# extension):
    /// <paramref name="character"/> was just typed at <paramref name="line"/>/<paramref name="column"/>; the edit it
    /// makes then, or null. For "/" making "///" above a member it's the doc comment skeleton, as a snippet whose $0 is
    /// where the caret goes (<see cref="LspAutoInsert.IsSnippet"/>).
    /// </summary>
    public async Task<LspAutoInsert?> OnAutoInsertAsync(
        string uri, int line, int column, string character, int tabSize, bool insertSpaces, CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/_vs_onAutoInsert", new Dictionary<string, object>
        {
            ["_vs_textDocument"] = new { uri },
            ["_vs_position"] = new { line, character = column },
            ["_vs_ch"] = character,
            ["_vs_options"] = new { tabSize, insertSpaces }
        }, ct);
        if (result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("_vs_textEdit", out var edit) || edit.ValueKind != JsonValueKind.Object
            || !edit.TryGetProperty("range", out var range))
            return null;
        var isSnippet = result.TryGetProperty("_vs_textEditFormat", out var format) && format.ValueKind == JsonValueKind.Number && format.GetInt32() == 2;
        return new LspAutoInsert(new LspTextEdit(ParseRange(range), Str(edit, "newText") ?? ""), isSnippet);
    }

    private static IReadOnlyList<LspTextEdit> ParseTextEdits(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Array)
            return [];

        return [.. result.EnumerateArray()
                  .Where(edit => edit.ValueKind == JsonValueKind.Object
                                 && edit.TryGetProperty("range", out _)
                                 && edit.TryGetProperty("newText", out _))
                  .Select(edit => new LspTextEdit(
                      ParseRange(edit.GetProperty("range")),
                      Str(edit, "newText") ?? ""))];
    }

    public Task<JsonElement> ExecuteCommandAsync(
        string command,
        JsonElement? arguments,
        CancellationToken ct = default)
        => RequestAsync("workspace/executeCommand", new
        {
            command,
            arguments = arguments is { ValueKind: JsonValueKind.Array } values
                ? values
                : JsonEmptyArray
        }, ct);


    public Task<JsonElement> ResolveFixAllAsync(
        JsonElement data,
        string scope,
        CancellationToken ct = default)
        => RequestAsync("codeAction/resolveFixAll", new
        {
            title = RoslynCodeActions.UniqueIdentifier(data),
            data,
            scope
        }, ct);
}
