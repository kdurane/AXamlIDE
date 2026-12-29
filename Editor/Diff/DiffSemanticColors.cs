using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AXamlIDE.Editor.Highlighting;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Languages;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Settings;
using AXamlIDE.Shell;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;

namespace AXamlIDE.Editor.Diff;

/// <summary>
/// The language server's colours (classes, properties, locals... see <see cref="SemanticHighlightController"/>) on
/// both sides of a diff, over TextMate's, so a diff is coloured as the editor colours the file.
///
/// The server only knows the file as it is now: the open file's text, or the file on disk when it isn't open (C#
/// only: Roslyn answers about a file of its projects without it being opened). The whole file is asked about, and
/// each side's lines take the colours of the file's lines:
///   - the same line (same number, same text), as for the right side of the unstaged changes, which is the file;
///   - else a line of the file with the same text, indentation aside (a line the change left alone, or moved);
///   - else, for a line only that side has (a removed line), each name the file uses for one kind of thing only
///     (SqlEditorViewModel is a class wherever it appears) gets that colour, outside comments and strings (TextMate's
///     scopes tell those).
/// A line the file has nothing like keeps TextMate's colours.
/// </summary>
public sealed class DiffSemanticColors : IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan LineTimeLimit = TimeSpan.FromMilliseconds(50);
    private const int MaxLinesForNames = 20_000;   // names outside comments need the side tokenized from the top

    private readonly string _filePath;
    private readonly IDocumentHost _documents;
    private readonly LanguageSessionService _languages;
    private readonly IEditorSettings _settings;
    private readonly EditorGrammars _grammars;
    private readonly (TextEditor Editor, SemanticColorizer Colorizer)[] _sides;
    private readonly DispatcherTimer _timer = new() { Interval = Delay };
    private CancellationTokenSource _cts = new();
    private SemanticTokenColors? _colors;
    private Registry? _registry;
    private Source? _source;   // the file's lines and their tokens, as last asked
    private LspClient? _client;   // whose refreshes are watched

    /// <summary>The file's text when the server was asked, and its tokens by line.</summary>
    private sealed record Source(
        string[] Lines,
        List<LspSemanticToken>[] TokensByLine,
        Dictionary<string, int> LineByText,   // trimmed text -> the first line with it
        Dictionary<string, string?> NameTypes);   // name -> its token type; null when it's more than one kind

    /// <summary>Construct after each editor's TextMate is installed: these colours go on top of it.</summary>
    public DiffSemanticColors(string filePath, IDocumentHost documents, LanguageSessionService languages,
        IEditorSettings settings, EditorGrammars grammars, params TextEditor[] editors)
    {
        _filePath = filePath;
        _documents = documents;
        _languages = languages;
        _settings = settings;
        _grammars = grammars;
        _sides = Array.ConvertAll(editors, editor => (editor, new SemanticColorizer()));
        foreach (var (editor, colorizer) in _sides)
            editor.TextArea.TextView.LineTransformers.Add(colorizer);
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            FetchAsync().Forget();
        };
        languages.ClientAttached += OnClientAttached;
        ThemeChanged();
    }

    private void OnClientAttached(Models.OpenDocument document)
    {
        if (string.Equals(document.Path, _filePath, StringComparison.Ordinal))
            Refresh();
    }

    /// <summary>A side's text changed (or the diff did): ask again a moment later.</summary>
    public void Refresh()
    {
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>The editor theme changed: the colours come from the new one (the tokens are the same).</summary>
    public void ThemeChanged()
    {
        _colors = _grammars.SemanticColorsFor(_grammars.LoadTheme(_settings.SelectedTheme));
        ShowAll();
    }

    private async Task FetchAsync()
    {
        _cts.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        if (!_settings.Features.SemanticHighlighting)
        {
            _source = null;
            ShowAll();
            return;
        }

        LspClient? client;
        string uri;
        string text;
        if (_documents.Find(_filePath) is { } open)
        {
            if (_languages.ConnectionFor(open) is not { Client: var openClient, Sync: var sync })
                return;   // not connected yet: OnClientAttached asks again
            sync.Flush();   // the server has to have the text we read
            client = openClient;
            uri = open.Uri;
            text = open.Document.Text;
        }
        else
        {
            if (!string.Equals(Path.GetExtension(_filePath), ".cs", StringComparison.OrdinalIgnoreCase))
                return;
            try
            {
                text = await File.ReadAllTextAsync(_filePath, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                return;
            }
            client = await _languages.ClientForLanguageAsync(LanguageIds.CSharp);
            uri = new Uri(_filePath).AbsoluteUri;
        }
        if (client is not { SupportsSemanticTokens: true } || ct.IsCancellationRequested)
            return;
        WatchRefresh(client);

        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
            lines[i] = lines[i].TrimEnd('\r');
        IReadOnlyList<LspSemanticToken> tokens;
        try
        {
            tokens = await client.SemanticTokensAsync(uri, new LspRange(0, 0, lines.Length - 1, lines[^1].Length), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is LspException or IOException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine($"[diff colours] {ex.Message}");
            return;
        }
        if (ct.IsCancellationRequested)
            return;
        _source = MakeSource(lines, tokens);
        ShowAll();
    }

    private static Source MakeSource(string[] lines, IReadOnlyList<LspSemanticToken> tokens)
    {
        var byLine = new List<LspSemanticToken>[lines.Length];
        for (var i = 0; i < byLine.Length; i++)
            byLine[i] = [];
        var names = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var token in tokens)
        {
            if (token.Line >= lines.Length || token.Character + token.Length > lines[token.Line].Length)
                continue;
            byLine[token.Line].Add(token);
            if (!SemanticTokenColors.IsName(token.Type))
                continue;
            var name = lines[token.Line].Substring(token.Character, token.Length);
            names[name] = names.TryGetValue(name, out var type) && type != token.Type ? null : token.Type;
        }

        var byText = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < lines.Length; i++)
            if (byLine[i].Count > 0)
                byText.TryAdd(lines[i].Trim(), i);
        return new Source(lines, byLine, byText, names);
    }

    private void ShowAll()
    {
        foreach (var (editor, colorizer) in _sides)
            Show(editor, colorizer);
    }

    private void Show(TextEditor editor, SemanticColorizer colorizer)
    {
        if (editor.Document is not { } document)
            return;
        var segments = new List<SemanticColorSegment>();
        if (_source is { } source && _colors is { } colors)
        {
            List<int>? unmatched = null;
            for (var number = 1; number <= document.LineCount; number++)
            {
                var line = document.GetLineByNumber(number);
                var text = document.GetText(line);
                var index = number - 1;
                if (index < source.Lines.Length && source.Lines[index] == text)
                {
                    AddTokens(segments, colors, source.TokensByLine[index], line.Offset, 0, line.Length);
                    continue;
                }
                var trimmed = text.Trim();
                if (trimmed.Length == 0)
                    continue;
                if (source.LineByText.TryGetValue(trimmed, out var match))
                {
                    var shift = (text.Length - text.TrimStart().Length) - (source.Lines[match].Length - source.Lines[match].TrimStart().Length);
                    AddTokens(segments, colors, source.TokensByLine[match], line.Offset, shift, line.Length);
                }
                else
                {
                    (unmatched ??= []).Add(number);
                }
            }
            if (unmatched is not null && document.LineCount <= MaxLinesForNames)
                AddNames(segments, colors, source, document, unmatched);
        }

        if (segments.Count == 0 && colorizer.IsEmpty)
            return;
        colorizer.Set(document, segments);
        editor.TextArea.TextView.Redraw();
    }

    private static void AddTokens(List<SemanticColorSegment> segments, SemanticTokenColors colors,
        List<LspSemanticToken> tokens, int lineOffset, int shift, int lineLength)
    {
        foreach (var token in tokens)
        {
            var start = token.Character + shift;
            if (colors.For(token.Type) is not { } brush || start < 0 || start + token.Length > lineLength)
                continue;
            segments.Add(new SemanticColorSegment(brush) { StartOffset = lineOffset + start, Length = token.Length });
        }
    }

    /// <summary>
    /// The lines the file has nothing like: the names in them that the file uses for one kind of thing, where
    /// TextMate (reading the side from the top, so it knows what's inside a comment or string) sees code.
    /// </summary>
    private void AddNames(List<SemanticColorSegment> segments, SemanticTokenColors colors, Source source,
        TextDocument document, List<int> lines)
    {
        if (_grammars.ScopeForFile(_filePath) is not { } scope)
            return;
        _registry ??= new Registry(_grammars);
        if (_registry.LoadGrammar(scope) is not { } grammar)
            return;

        IStateStack? state = null;
        var next = 0;
        for (var number = 1; number <= lines[^1] && next < lines.Count; number++)
        {
            var line = document.GetLineByNumber(number);
            var text = document.GetText(line);
            var result = grammar.TokenizeLine(text, state, LineTimeLimit);
            state = result.RuleStack;
            if (number != lines[next])
                continue;
            next++;
            foreach (var token in result.Tokens)
            {
                if (!IsCode(token.Scopes))
                    continue;
                var end = Math.Min(token.EndIndex, text.Length);
                for (var at = token.StartIndex; at < end;)
                {
                    if (!IsNameStart(text[at]))
                    {
                        at++;
                        continue;
                    }
                    var start = at;
                    while (at < end && IsNamePart(text[at]))
                        at++;
                    if (source.NameTypes.TryGetValue(text[start..at], out var type) && type is not null
                        && colors.For(type) is { } brush)
                        segments.Add(new SemanticColorSegment(brush) { StartOffset = line.Offset + start, Length = at - start });
                }
            }
        }
    }

    /// <summary>Code, not a comment, string or keyword (the holes of an interpolated string are code).</summary>
    private static bool IsCode(IList<string> scopes)
    {
        for (var i = scopes.Count - 1; i >= 0; i--)
        {
            var scope = scopes[i];
            if (scope.StartsWith("meta.interpolation", StringComparison.Ordinal))
                return true;
            if (scope.StartsWith("comment", StringComparison.Ordinal) || scope.StartsWith("string", StringComparison.Ordinal)
                || scope.StartsWith("keyword", StringComparison.Ordinal) || scope.StartsWith("storage", StringComparison.Ordinal)
                || scope.StartsWith("constant", StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static bool IsNameStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private void WatchRefresh(LspClient client)
    {
        if (ReferenceEquals(_client, client))
            return;
        Unwatch();
        _client = client;
        client.SemanticTokensRefreshRequested += OnServerChanged;
        client.ProjectInitializationComplete += OnServerChanged;
    }

    private void OnServerChanged() => Dispatcher.UIThread.Post(Refresh);

    private void Unwatch()
    {
        if (_client is null)
            return;
        _client.SemanticTokensRefreshRequested -= OnServerChanged;
        _client.ProjectInitializationComplete -= OnServerChanged;
        _client = null;
    }

    public void Dispose()
    {
        _timer.Stop();
        _cts.Cancel();
        _languages.ClientAttached -= OnClientAttached;
        Unwatch();
    }
}
