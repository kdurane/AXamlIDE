using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Editor.Highlighting;

/// <summary>
/// Highlights other occurrences: of the selected text when there's a selection; else, in C#, of the symbol at the
/// caret, as Visual Studio, VS Code and Rider do. Those come from the language server (textDocument/documentHighlight)
/// a moment after the caret stops, so they're the symbol's real uses (not same-named others), and assignments to it
/// get the stronger colour.
/// </summary>
public sealed class OccurrenceController
{
    private static readonly TimeSpan CaretDelay = TimeSpan.FromMilliseconds(250);

    private readonly EditorContext _ctx;
    private readonly OccurrenceRenderer _renderer = new();
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _request;
    private bool _showingSymbolUses;

    /// <summary>Where the selected text (or the caret's symbol) occurs in the document.</summary>
    public IReadOnlyList<TextSegment> Segments => _renderer.Segments;

    /// <summary>The occurrences were recomputed.</summary>
    public event Action? Changed;

    public OccurrenceController(EditorContext ctx)
    {
        _ctx = ctx;
        _timer = new DispatcherTimer { Interval = CaretDelay };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            RequestSymbolUses();
        };

        ctx.Editor.TextArea.TextView.BackgroundRenderers.Add(_renderer);

        ctx.Editor.TextArea.SelectionChanged += (_, _) => Update();
        ctx.Editor.TextArea.Caret.PositionChanged += (_, _) => OnCaretMoved();
        ctx.TextChanged += _ => Update();   // symbol uses go at once: they'd be in the wrong places
        ctx.Attached += _ => Update(); // also covers the "no tab open" reset
        ctx.FeaturesChanged += Update;
    }

    private void Update()
    {
        CancelRequest();
        var editor = _ctx.Editor;
        var selectedText = editor.TextArea.Selection.IsEmpty || !_ctx.Settings.Features.HighlightSelectionOccurrences
            ? null
            : editor.SelectedText;

        _showingSymbolUses = false;
        _renderer.Update(_ctx.Active?.Document, selectedText);
        Redraw();
        if (editor.TextArea.Selection.IsEmpty)
            _timer.Start();
    }

    private void OnCaretMoved()
    {
        if (!_ctx.Editor.TextArea.Selection.IsEmpty)
            return;   // SelectionChanged covers it
        // Still in one of the highlighted uses: they stay, nothing to ask.
        var caret = _ctx.Editor.CaretOffset;
        if (_showingSymbolUses && _renderer.Segments.Any(s => s.StartOffset <= caret && caret <= s.EndOffset))
            return;
        CancelRequest();
        _timer.Stop();
        _timer.Start();
    }

    private async void RequestSymbolUses()
    {
        if (_ctx.Active is not { LanguageId: LanguageIds.CSharp } document
            || !_ctx.Settings.Features.HighlightSymbolUses
            || !_ctx.Editor.TextArea.Selection.IsEmpty
            || _ctx.Languages.ConnectionFor(document) is not { } connection
            || !connection.Client.SupportsDocumentHighlight)
        {
            ClearSymbolUses();
            return;
        }

        var cts = new CancellationTokenSource();
        _request = cts;
        try
        {
            connection.Sync.Flush();
            var version = connection.Sync.Version;
            var caret = _ctx.Editor.CaretOffset;
            var at = document.Document.GetLocation(caret);
            var highlights = await connection.Client.DocumentHighlightAsync(document.Uri, at.Line - 1, at.Column - 1, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(_ctx.Active, document)
                || connection.Sync.HasPendingChanges || connection.Sync.Version != version
                || _ctx.Editor.CaretOffset != caret || !_ctx.Editor.TextArea.Selection.IsEmpty)
                return;

            _showingSymbolUses = highlights.Count > 0;
            // Roslyn can send one range twice (read and written: "x += 1"): drawn once, as a write.
            _renderer.SetSymbolUses(highlights
                .GroupBy(h => h.Range)
                .Select(g => (
                    Start: document.OffsetOf(g.Key.StartLine, g.Key.StartChar),
                    End: document.OffsetOf(g.Key.EndLine, g.Key.EndChar),
                    Write: g.Any(h => h.Kind == DocumentHighlightKind.Write)))
                .Where(use => use.End > use.Start));
            Redraw();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Cancelled, or the server couldn't say: no highlights is fine.
        }
        finally
        {
            if (ReferenceEquals(_request, cts))
                _request = null;
            cts.Dispose();
        }
    }

    private void ClearSymbolUses()
    {
        if (!_showingSymbolUses)
            return;
        _showingSymbolUses = false;
        _renderer.SetSymbolUses([]);
        Redraw();
    }

    private void CancelRequest()
    {
        _request?.Cancel();
        _request = null;
    }

    private void Redraw()
    {
        _ctx.Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        Changed?.Invoke();
    }
}
