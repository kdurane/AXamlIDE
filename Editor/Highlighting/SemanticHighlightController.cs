using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Models;
using AXamlIDE.Services.Lsp;
using TextMateSharp.Themes;

namespace AXamlIDE.Editor.Highlighting;

/// <summary>
/// Semantic colouring: names are coloured by what they are (class, interface, struct, parameter, local, field,
/// method...). TextMate colours by syntax alone, so it can't tell that Console
/// is a class or that count is a parameter; the language server can (textDocument/semanticTokens).
///
/// Only the lines on screen are asked about, a moment after typing stops (see <see cref="VisibleLinesFetcher"/>);
/// an answer that arrives after more typing is moved through the edits, and names an edit touched keep TextMate's
/// colours until the next answer.
/// </summary>
public sealed class SemanticHighlightController : IDisposable
{
    private static readonly TimeSpan TypingDelay = TimeSpan.FromMilliseconds(300);

    private readonly EditorContext _ctx;
    private readonly EditorGrammars _grammars;
    private readonly SemanticColorizer _colorizer = new();
    private readonly VisibleLinesFetcher _fetcher;
    private SemanticTokenColors? _colors;
    private LspClient? _refreshSource;
    private (int First, int Last) _asked = (-1, -1);   // the lines (0-based) the last request covered, besides...
    private HashSet<int> _askedExtra = [];             // ...these lines it asked about on their own

    /// <summary>
    /// Lines (1-based) to colour too wherever they are, though off screen: the pinned sticky-scroll headers, which
    /// can be far above (the class's line).
    /// </summary>
    public Func<IReadOnlyList<int>>? ExtraLines { get; set; }

    /// <summary>New colours went into the editor (after its redraw was asked for).</summary>
    public event Action? ColorsShown;

    /// <summary>Construct after TextMate is installed: its colours have to be drawn first, so these go on top.</summary>
    public SemanticHighlightController(EditorContext ctx, EditorGrammars grammars)
    {
        _ctx = ctx;
        _grammars = grammars;
        ctx.Editor.TextArea.TextView.LineTransformers.Add(_colorizer);
        _fetcher = new VisibleLinesFetcher(ctx, TypingDelay,
            client => client.SupportsSemanticTokens && ctx.Settings.Features.SemanticHighlighting, FetchAsync);
        ctx.Detaching += _ => _colorizer.Clear();
        ctx.FeaturesChanged += () =>
        {
            if (ctx.Settings.Features.SemanticHighlighting)
            {
                _fetcher.Refresh();
            }
            else if (!_colorizer.IsEmpty)
            {
                _colorizer.Clear();
                ctx.Editor.TextArea.TextView.Redraw();
            }
        };
    }

    /// <summary>The editor's theme changed: take the colours from the new one.</summary>
    public void SetTheme(IRawTheme theme)
    {
        _colors = _grammars.SemanticColorsFor(theme);
        _fetcher.Refresh();
    }

    private async Task<Action<IReadOnlyList<ContentChange>>?> FetchAsync(LspClient client, OpenDocument document, LspRange range, CancellationToken ct)
    {
        WatchRefresh(client);
        var tokens = await client.SemanticTokensAsync(document.Uri, range, ct);
        var extra = new HashSet<int>();
        foreach (var line in ExtraLines?.Invoke() ?? [])
        {
            var index = line - 1;
            if ((index >= range.StartLine && index <= range.EndLine) || index >= document.Document.LineCount || !extra.Add(index))
                continue;
            var lineRange = new LspRange(index, 0, index, document.Document.GetLineByNumber(line).Length);
            tokens = [.. tokens, .. await client.SemanticTokensAsync(document.Uri, lineRange, ct)];
        }
        return changes =>
        {
            _asked = (range.StartLine, range.EndLine);
            _askedExtra = extra;
            Show(document, MoveThrough(tokens, changes));
        };
    }

    /// <summary>
    /// The <see cref="ExtraLines"/> changed: ask again if one of them isn't coloured yet (outside what was asked about).
    /// </summary>
    public void ExtraLinesChanged()
    {
        if (!_ctx.Settings.Features.SemanticHighlighting)
            return;
        foreach (var line in ExtraLines?.Invoke() ?? [])
        {
            var index = line - 1;
            if ((index < _asked.First || index > _asked.Last) && !_askedExtra.Contains(index))
            {
                _fetcher.Refresh();
                return;
            }
        }
    }

    /// <summary>Tokens worked out before <paramref name="changes"/>, moved through them; ones an edit touched go.</summary>
    private static IReadOnlyList<LspSemanticToken> MoveThrough(IReadOnlyList<LspSemanticToken> tokens, IReadOnlyList<ContentChange> changes)
    {
        if (changes.Count == 0)
            return tokens;
        var moved = new List<LspSemanticToken>(tokens.Count);
        foreach (var token in tokens)
        {
            // A token is on one line, so its end is Length further along it.
            if (TextChangeHistory.Map((token.Line, token.Character, token.Line, token.Character + token.Length), changes)
                is { } range && range.StartLine == range.EndLine)
                moved.Add(token with { Line = range.StartLine, Character = range.StartChar });
        }
        return moved;
    }

    private void Show(OpenDocument document, IReadOnlyList<LspSemanticToken> tokens)
    {
        if (_colors is not { } colors)
            return;

        var text = document.Document;
        var segments = new List<SemanticColorSegment>();
        foreach (var token in tokens)
        {
            if (colors.For(token.Type) is not { } brush || token.Line >= text.LineCount)
                continue;
            var line = text.GetLineByNumber(token.Line + 1);
            var start = line.Offset + Math.Min(token.Character, line.Length);
            var end = Math.Min(start + token.Length, line.EndOffset);
            if (end > start)
                segments.Add(new SemanticColorSegment(brush) { StartOffset = start, Length = end - start });
        }

        if (segments.Count == 0 && _colorizer.IsEmpty)
            return;
        _colorizer.Set(text, segments);
        _ctx.Editor.TextArea.TextView.Redraw();
        ColorsShown?.Invoke();
    }

    private void WatchRefresh(LspClient client)
    {
        if (ReferenceEquals(_refreshSource, client))
            return;
        _refreshSource?.SemanticTokensRefreshRequested -= _fetcher.Refresh;
        _refreshSource = client;
        client.SemanticTokensRefreshRequested += _fetcher.Refresh;
    }

    public void Dispose()
    {
        _refreshSource?.SemanticTokensRefreshRequested -= _fetcher.Refresh;
        _refreshSource = null;
        _fetcher.Dispose();
    }
}
