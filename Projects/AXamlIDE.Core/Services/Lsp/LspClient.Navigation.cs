using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AXamlIDE.Services.Lsp;

/// <summary>
/// Navigation beyond definition and references: implementations, type definitions, the symbol's other uses in the file,
/// selection ranges, range formatting, prepare-rename, and the call and type hierarchies.
/// </summary>
public sealed partial class LspClient
{
    public async Task<IReadOnlyList<LspLocation>> ImplementationAsync(string uri, int line, int character, CancellationToken ct = default)
        => ParseLocations(await RequestAsync("textDocument/implementation", Position(uri, line, character), ct));

    public async Task<IReadOnlyList<LspLocation>> TypeDefinitionAsync(string uri, int line, int character, CancellationToken ct = default)
        => ParseLocations(await RequestAsync("textDocument/typeDefinition", Position(uri, line, character), ct));

    /// <summary>The uses of the symbol at the position in this file (the declaration included), each read or written.</summary>
    public async Task<IReadOnlyList<LspDocumentHighlight>> DocumentHighlightAsync(string uri, int line, int character, CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/documentHighlight", Position(uri, line, character), ct);
        if (result.ValueKind != JsonValueKind.Array)
            return [];
        return [.. result.EnumerateArray()
            .Where(h => h.ValueKind == JsonValueKind.Object && h.TryGetProperty("range", out _))
            .Select(h => new LspDocumentHighlight(
                ParseRange(h.GetProperty("range")),
                h.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.Number
                    ? (DocumentHighlightKind)kind.GetInt32()
                    : DocumentHighlightKind.Text))];
    }

    /// <summary>
    /// The ranges around the position that make sense to select, innermost first (a word, the expression, the
    /// statement, the block...): Expand Selection steps out through them.
    /// </summary>
    public async Task<IReadOnlyList<LspRange>> SelectionRangesAsync(string uri, int line, int character, CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/selectionRange", new
        {
            textDocument = new { uri },
            positions = new[] { new { line, character } }
        }, ct);
        var ranges = new List<LspRange>();
        if (result.ValueKind != JsonValueKind.Array || result.GetArrayLength() == 0)
            return ranges;
        var current = result[0];
        while (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("range", out var range))
        {
            ranges.Add(ParseRange(range));
            if (!current.TryGetProperty("parent", out current))
                break;
        }
        return ranges;
    }

    public async Task<IReadOnlyList<LspTextEdit>> RangeFormattingAsync(
        string uri, LspRange range, int tabSize, bool insertSpaces, CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/rangeFormatting", new
        {
            textDocument = new { uri },
            range = Range(range),
            options = new { tabSize, insertSpaces }
        }, ct);
        return ParseTextEdits(result);
    }

    /// <summary>The range of the renameable symbol at the position, or null when there's nothing to rename there.</summary>
    public async Task<LspRange?> PrepareRenameAsync(string uri, int line, int character, CancellationToken ct = default)
    {
        var result = await RequestAsync("textDocument/prepareRename", Position(uri, line, character), ct);
        return result.ValueKind switch
        {
            // Range, or { range, placeholder }, or { defaultBehavior: true }
            JsonValueKind.Object when result.TryGetProperty("start", out _) => ParseRange(result),
            JsonValueKind.Object when result.TryGetProperty("range", out var range) => ParseRange(range),
            JsonValueKind.Object => new LspRange(line, character, line, character),
            _ => null
        };
    }

    // ------------------------------------------------------------------ call hierarchy

    public async Task<IReadOnlyList<LspHierarchyItem>> PrepareCallHierarchyAsync(string uri, int line, int character, CancellationToken ct = default)
        => ParseHierarchyItems(await RequestAsync("textDocument/prepareCallHierarchy", Position(uri, line, character), ct));

    /// <summary>Who calls <paramref name="item"/>, each with where in the caller the calls are.</summary>
    public async Task<IReadOnlyList<LspHierarchyCall>> IncomingCallsAsync(LspHierarchyItem item, CancellationToken ct = default)
        => ParseCalls(await RequestAsync("callHierarchy/incomingCalls", new { item = item.Raw }, ct), "from");

    /// <summary>What <paramref name="item"/> calls, each with where in <paramref name="item"/> the calls are.</summary>
    public async Task<IReadOnlyList<LspHierarchyCall>> OutgoingCallsAsync(LspHierarchyItem item, CancellationToken ct = default)
        => ParseCalls(await RequestAsync("callHierarchy/outgoingCalls", new { item = item.Raw }, ct), "to");

    // ------------------------------------------------------------------ type hierarchy

    public async Task<IReadOnlyList<LspHierarchyItem>> PrepareTypeHierarchyAsync(string uri, int line, int character, CancellationToken ct = default)
        => ParseHierarchyItems(await RequestAsync("textDocument/prepareTypeHierarchy", Position(uri, line, character), ct));

    /// <summary>The base class and interfaces of <paramref name="item"/>.</summary>
    public async Task<IReadOnlyList<LspHierarchyItem>> SupertypesAsync(LspHierarchyItem item, CancellationToken ct = default)
        => ParseHierarchyItems(await RequestAsync("typeHierarchy/supertypes", new { item = item.Raw }, ct));

    /// <summary>The types that derive from or implement <paramref name="item"/>.</summary>
    public async Task<IReadOnlyList<LspHierarchyItem>> SubtypesAsync(LspHierarchyItem item, CancellationToken ct = default)
        => ParseHierarchyItems(await RequestAsync("typeHierarchy/subtypes", new { item = item.Raw }, ct));

    // ------------------------------------------------------------------ parsing

    private static object Position(string uri, int line, int character)
        => new { textDocument = new { uri }, position = new { line, character } };

    private static object Range(LspRange range) => new
    {
        start = new { line = range.StartLine, character = range.StartChar },
        end = new { line = range.EndLine, character = range.EndChar }
    };

    internal static IReadOnlyList<LspHierarchyItem> ParseHierarchyItems(JsonElement result)
        => result.ValueKind == JsonValueKind.Array
            ? [.. result.EnumerateArray().Select(ParseHierarchyItem).OfType<LspHierarchyItem>()]
            : [];

    private static IReadOnlyList<LspHierarchyCall> ParseCalls(JsonElement result, string itemProperty)
    {
        if (result.ValueKind != JsonValueKind.Array)
            return [];
        var calls = new List<LspHierarchyCall>();
        foreach (var call in result.EnumerateArray())
        {
            if (call.ValueKind != JsonValueKind.Object || !call.TryGetProperty(itemProperty, out var itemElement)
                || ParseHierarchyItem(itemElement) is not { } item)
                continue;
            IReadOnlyList<LspRange> ranges = call.TryGetProperty("fromRanges", out var fromRanges) && fromRanges.ValueKind == JsonValueKind.Array
                ? [.. fromRanges.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).Select(ParseRange)]
                : [];
            calls.Add(new LspHierarchyCall(item, ranges));
        }
        return calls;
    }

    private static LspHierarchyItem? ParseHierarchyItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || Str(item, "name") is not { } name || Str(item, "uri") is not { } uri
            || !item.TryGetProperty("range", out var range))
            return null;
        var selection = item.TryGetProperty("selectionRange", out var selectionRange) ? ParseRange(selectionRange) : ParseRange(range);
        return new LspHierarchyItem(
            name,
            item.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.Number ? kind.GetInt32() : 0,
            Str(item, "detail"),
            uri,
            ParseRange(range),
            selection,
            item);   // the response is already a clone (HandleResponse): sent back as-is to expand it
    }
}

public enum DocumentHighlightKind { Text = 1, Read = 2, Write = 3 }

public sealed record LspDocumentHighlight(LspRange Range, DocumentHighlightKind Kind);

/// <summary>
/// A call or type hierarchy item: a method, property or type. <paramref name="Raw"/> is the server's object, sent back
/// to ask for its callers, callees, base or derived types.
/// </summary>
/// <param name="Kind">The LSP SymbolKind (5 class, 6 method, 11 interface...).</param>
/// <param name="Detail">Roslyn: the containing type or namespace.</param>
public sealed record LspHierarchyItem(string Name, int Kind, string? Detail, string Uri, LspRange Range, LspRange SelectionRange, JsonElement Raw);

/// <summary>A caller (incoming) or callee (outgoing) and the ranges of the calls (in the caller, for both).</summary>
public sealed record LspHierarchyCall(LspHierarchyItem Item, IReadOnlyList<LspRange> FromRanges);
