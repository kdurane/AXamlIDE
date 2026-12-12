using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AXamlIDE.Editor.Hover;
using AXamlIDE.Editor.Snippets;
using AXamlIDE.Models;
using AXamlIDE.Services.Lsp;
using static AXamlIDE.Editor.NameChars;
using AXamlIDE.Shell;

namespace AXamlIDE.Editor.CodeCompletion;

/// <summary>
/// Completion popup. AXAML uses the built-in XAML completion engine; other languages ask the language server.
/// </summary>
public sealed class CompletionController
{
    private readonly EditorContext _ctx;
    private readonly HoverController _hover;
    private readonly SnippetController _snippets;
    private readonly XamlSourceMembers _sourceMembers;

    private CompletionWindow? _completionWindow;
    private CompletionWindow? _incompleteWindow;   // the open list, when the server left items out of it
    private int _completionSeq;

    public CompletionController(EditorContext ctx, HoverController hover, SnippetController snippets)
    {
        _ctx = ctx;
        _hover = hover;
        _snippets = snippets;
        _sourceMembers = new XamlSourceMembers(ctx.Languages, ctx.Xaml);

        ctx.Detaching += _ => Close();
    }

    public bool IsOpen => _completionWindow is not null;

    /// <summary>
    /// The open list is incomplete: the server left items out (there were too many, or some were still loading), so
    /// typing more of the word should ask again (<see cref="ShowCompletionAsync"/> then refills the open list).
    /// </summary>
    public bool IsIncomplete => _incompleteWindow is not null && ReferenceEquals(_incompleteWindow, _completionWindow);

    public void Close() => _completionWindow?.Close();

    // Typing something that isn't part of a name (=, space, >, ...) commits the selected item.
    // Called from TypingController (TextArea.TextEntering).
    public void HandleTextEntering(TextInputEventArgs e)
    {
        if (_completionWindow is not { } window || string.IsNullOrEmpty(e.Text) || IsNameChar(e.Text[0]) || e.Text == "}")
            return;

        // Nothing typed into the list (it opened on a trigger, or what was typed was deleted again): a character
        // that isn't part of a name is just typed, as in VS Code. Otherwise "p", Backspace, "{" would put in the
        // first "p" item, and "</" straight after the "<" list would put in its first element.
        if (_ctx.Editor.CaretOffset <= window.StartOffset)
        {
            window.Close();
            return;
        }

        // A snippet only goes in with Tab or Enter, as in Visual Studio: typing anything else just carries on typing.
        if (window.CompletionList.SelectedItem is SnippetCompletionData)
            window.Close();
        // Not one of the item's commit characters (or a suggestion-mode list, where none are): just type it.
        else if (window.CompletionList.SelectedItem is LspCompletionData data && !data.CommitsOn(e.Text[0]))
            window.Close();
        else
            window.CompletionList.RequestInsertion(e);
    }

    public async Task ShowCompletionAsync(OpenDocument doc, string? triggerChar)
    {
        var editor = _ctx.Editor;
        var seq = ++_completionSeq;
        var caret = editor.CaretOffset;

        if (doc.LanguageId == LanguageIds.Axaml)
        {
            var requestedText = doc.Document.Text;
            try
            {
                // Properties the view models have gained since the last build ([ObservableProperty], [RelayCommand]).
                await _sourceMembers.UpdateAsync(requestedText, TimeSpan.FromMilliseconds(300));
                var result = await _ctx.Xaml.GetCompletionsAsync(doc.Path, requestedText, caret);
                if (seq != _completionSeq)
                    return;   // superseded: don't fall through and ask the server on behalf of a stale request
                if (result is { Completions.Count: > 0 }
                    && ReferenceEquals(doc, _ctx.Active)
                    && editor.CaretOffset == caret
                    && doc.Document.Text == requestedText)
                {
                    var engineStart = Math.Clamp(result.StartPosition, 0, caret);
                    var engineWindow = new CompletionWindow(editor.TextArea) { StartOffset = engineStart };
                    foreach (var completion in result.Completions)
                    {
                        Action? retrigger = completion.TriggerCompletionAfterInsert
                            ? () => Dispatcher.UIThread.Post(() =>
                            {
                                if (ReferenceEquals(doc, _ctx.Active))
                                    ShowCompletionAsync(doc, triggerChar: null).Forget();
                            })
                            : null;
                        engineWindow.CompletionList.CompletionData.Add(
                            new XamlEngineCompletionData(completion, retrigger));
                    }

                    AddSnippets(engineWindow, doc, engineStart);
                    ShowCompletionWindow(engineWindow, doc, engineStart, caret);
                    // "{" in an attribute value: Binding is by far the most common, so Tab takes it
                    if (triggerChar == "{"
                        && engineWindow.CompletionList.CompletionData.FirstOrDefault(d => d.Text == "Binding") is { } binding)
                        engineWindow.CompletionList.SelectedItem = binding;

                    return;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AXAML completion] {ex}");
                _ctx.Status($"AXAML completion unavailable: {ex.Message}");
            }
        }

        if (_ctx.Languages.ConnectionFor(doc) is not { Client: var client, Sync: var sync })
        {
            ShowSnippetsOnly(doc, seq, caret);   // AXAML text between elements: no engine items, but "grid" + Tab works here
            return;
        }

        sync.Flush(); // the server has to see what's on screen
        var loc = doc.Document.GetLocation(caret);
        LspCompletionList list;
        try
        {
            list = await client.CompletionAsync(doc.Uri, loc.Line - 1, loc.Column - 1, triggerChar);
        }
        catch (Exception)
        {
            return; // server error or exited: just no popup
        }

        // Nothing to show, a newer request superseded this one, the tab changed, or the caret went backwards.
        if (seq != _completionSeq || !ReferenceEquals(doc, _ctx.Active) || editor.CaretOffset < caret)
            return;
        var items = list.Items;
        if (items.Count == 0)
            return;
        // Roslyn opens a list for "(", "," and so on in an argument list. As in Visual Studio, it only shows when there is
        // something that fits the parameter (an enum's members...); otherwise parameter info is enough, not every type A-Z.
        var preselected = items.FirstOrDefault(i => i.Preselect);
        if (preselected is null && IsArgumentListTrigger(doc.Document, caret, triggerChar))
            return;

        // The server knows where the word being completed starts; otherwise walk back over name characters.
        var start = items[0].Edit is { } first
            ? doc.OffsetOf(first.Range.StartLine, first.Range.StartChar)
            : WordStart(doc.Document, caret);
        start = Math.Min(start, caret);

        var rank = 0;
        var data = new List<ICompletionData>(items.Count);
        var highlighter = doc.LanguageId == LanguageIds.CSharp ? _ctx.Highlighter : null;   // details are C# signatures
        foreach (var item in items.OrderBy(i => i.SortText ?? i.Label, StringComparer.Ordinal))
        {
            var editStart = item.Edit is { } edit
                ? doc.OffsetOf(edit.Range.StartLine, edit.Range.StartChar)
                : start;
            data.Add(new LspCompletionData(item, editStart, priority: -rank++, client, doc.Path, highlighter, list.SuggestionMode));
        }

        // Asked again because the open list was incomplete: refill it rather than open another (no flicker, and the
        // selection stays on the item the typing matches).
        if (IsIncomplete && _completionWindow is { } open && open.StartOffset == start)
        {
            Refill(open, data, doc, start);
            if (!list.IsIncomplete)
                _incompleteWindow = null;
            return;
        }

        var window = new CompletionWindow(editor.TextArea) { StartOffset = start };
        foreach (var item in data)
            window.CompletionList.CompletionData.Add(item);
        AddSnippets(window, doc, start);

        // The selected item is resolved (its documentation, the using it adds) while the user looks at it.
        window.CompletionList.SelectionChanged += (_, _) => (window.CompletionList.SelectedItem as LspCompletionData)?.Resolve();

        ShowCompletionWindow(window, doc, start, caret);
        if (preselected is not null && data.OfType<LspCompletionData>().FirstOrDefault(d => ReferenceEquals(d.Item, preselected)) is { } pick)
            window.CompletionList.SelectedItem = pick;
        _incompleteWindow = list.IsIncomplete ? window : null;
    }

    /// <summary>"(", "[" or "," typed, or a space after one of them: the start of an argument (or of an index, or a
    /// tuple's next element).</summary>
    private static bool IsArgumentListTrigger(TextDocument document, int caret, string? triggerChar)
    {
        if (triggerChar is "(" or "[" or ",")
            return true;
        if (triggerChar != " ")
            return false;
        var at = caret - 1;
        while (at > 0 && char.IsWhiteSpace(document.GetCharAt(at - 1)))
            at--;
        return at > 0 && document.GetCharAt(at - 1) is '(' or '[' or ',';
    }

    /// <summary>Swap the open list's items for a new answer, keeping the filters (the kinds picked, the word typed so far).</summary>
    private void Refill(CompletionWindow window, IReadOnlyList<ICompletionData> data, OpenDocument doc, int start)
    {
        if (window.CompletionList.DataContext is not CompletionKindFilters filters)
            return;
        var caret = _ctx.Editor.CaretOffset;
        filters.Query = caret > start ? doc.Document.GetText(start, caret - start) : "";
        filters.SetItems([.. data, .. _snippets.CompletionItems(doc, start)]);
    }

    /// <summary>The language's snippets go in every list (below the server's items; see SnippetCompletionData).</summary>
    private void AddSnippets(CompletionWindow window, OpenDocument doc, int start)
    {
        foreach (var snippet in _snippets.CompletionItems(doc, start))
            window.CompletionList.CompletionData.Add(snippet);
    }

    /// <summary>No other items: a list of just the snippets whose prefix starts with the word being typed, if any.</summary>
    private void ShowSnippetsOnly(OpenDocument doc, int seq, int caret)
    {
        // Called after an await on the AXAML route: the tab or caret may have moved on without a new request.
        if (seq != _completionSeq || !ReferenceEquals(doc, _ctx.Active) || _ctx.Editor.CaretOffset != caret)
            return;
        var start = WordStart(doc.Document, caret);
        if (start == caret)
            return;
        var typed = doc.Document.GetText(start, caret - start);
        var matches = _snippets.CompletionItems(doc, start)
            .Where(snippet => snippet.Text.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 0)
            return;
        var window = new CompletionWindow(_ctx.Editor.TextArea) { StartOffset = start };
        foreach (var snippet in matches)
            window.CompletionList.CompletionData.Add(snippet);

        // Gone once the word stops matching ("s" offers svm, "string" nothing): an empty list would swallow Tab and Enter.
        void OnTyped(object? sender, TextInputEventArgs e)
        {
            var end = _ctx.Editor.CaretOffset;
            var word = end > start ? doc.Document.GetText(start, end - start) : "";
            if (!matches.Any(snippet => snippet.Text.StartsWith(word, StringComparison.OrdinalIgnoreCase)))
                window.Close();
        }
        _ctx.Editor.TextArea.TextEntered += OnTyped;
        window.Closed += (_, _) => _ctx.Editor.TextArea.TextEntered -= OnTyped;
        ShowCompletionWindow(window, doc, start, caret);
    }

    private void ShowCompletionWindow(CompletionWindow window, OpenDocument doc, int start, int caret)
    {
        var document = doc.Document;
        _completionWindow?.Close();
        _hover.Hide(resetOffset: true);

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_completionWindow, window)) _completionWindow = null;
            if (ReferenceEquals(_incompleteWindow, window)) _incompleteWindow = null;
        };

        // VS's kind filters under the list, and the typed letters highlighted in each row (CompletionItemLabel).
        var list = window.CompletionList;
        var filters = new CompletionKindFilters(list, doc.LanguageId);
        list.DataContext = filters;
        void TrackTyped()
        {
            var offset = _ctx.Editor.CaretOffset;
            var typed = offset > window.StartOffset && window.StartOffset <= document.TextLength
                ? document.GetText(window.StartOffset, Math.Min(offset, document.TextLength) - window.StartOffset)
                : "";
            filters.Query = typed;
            CompletionItemLabel.SetQuery(list, typed);
        }
        void OnCaretMoved(object? sender, EventArgs e) => TrackTyped();
        _ctx.Editor.TextArea.Caret.PositionChanged += OnCaretMoved;
        window.Closed += (_, _) => _ctx.Editor.TextArea.Caret.PositionChanged -= OnCaretMoved;

        // Alt+letter toggles a kind filter, as in VS (before the window's own menus see Alt+letter).
        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers == KeyModifiers.Alt && e.Key is >= Key.A and <= Key.Z && filters.Toggle((char)('A' + (e.Key - Key.A))))
                e.Handled = true;
        }
        _ctx.Editor.TextArea.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        window.Closed += (_, _) => _ctx.Editor.TextArea.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);

        _completionWindow = window;
        window.Show();
        TrackTyped();
        filters.SetItems([.. list.CompletionData]);   // also filters by anything already typed after the word start
    }
}
