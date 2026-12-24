using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AXamlIDE.Models;
using AXamlIDE.Services.Editor;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Workspace;
using AXamlIDE.Shell;

namespace AXamlIDE.Editor.CodeActions;

/// <summary>
/// Adds a missing using by itself (as VS does): when Roslyn reports a type or name it can't find in C# just typed or
/// pasted, and its fixes offer exactly one "using X;", that's applied, without a word. Several candidates (two
/// namespaces with a Timer) are left to Ctrl+.; whatever the using causes next (an ambiguity) is the user's to sort.
///
/// Only code edited in this tab since it opened counts (a file opened with errors isn't touched), not undo/redo
/// (undoing an added using doesn't put it back), and not the word the caret is still on ("Pat" on the way to
/// "PathGeometry"): that's looked at once the caret leaves it. One using per round: each fix's edit is worked out
/// against the text as it was, so the next waits for Roslyn's next report. Settings > IntelliSense.
/// </summary>
public sealed class AutoUsingController
{
    // Can't find a type or namespace, a name, an extension method (Where without System.Linq), a query pattern.
    private static readonly HashSet<string> MissingNameCodes = ["CS0246", "CS0103", "CS1061", "CS1935"];

    /// <summary>At most this many different missing names are asked about in one round (a request each).</summary>
    private const int MaxNamesPerRound = 8;

    private readonly EditorContext _ctx;
    private readonly WorkspaceEditService _edits;
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private TextSegmentCollection<TextSegment>? _edited;   // what's been typed or pasted since the tab opened
    private TextSegmentCollection<TextSegment>? _handled;  // names already fixed, or left for Ctrl+.
    private TextDocument? _document;
    private bool _running, _runAgain, _waitingAtCaret, _applying;

    /// <summary>
    /// The completion list is open: no using goes in meanwhile, or the list's replacement range would be off by the
    /// using's length when an item is picked (it replaced the wrong text). Set by EditorPaneView.
    /// </summary>
    public Func<bool> IsCompletionOpen { get; set; } = () => false;

    public AutoUsingController(EditorContext ctx, WorkspaceEditService edits)
    {
        _ctx = ctx;
        _edits = edits;
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            RunAsync().Forget();
        };
        ctx.Attached += Attach;
        ctx.Detaching += _ => Detach();
        // A name skipped while the caret was on it is looked at once the caret moves off it.
        ctx.Editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (_waitingAtCaret)
                Settle();
        };
    }

    /// <summary>Roslyn's diagnostics for the tab changed (EditorPaneView passes it on).</summary>
    public void DiagnosticsChanged() => Settle();

    private void Settle()
    {
        _settle.Stop();
        _settle.Start();
    }

    private void Attach(OpenDocument? document)
    {
        Detach();
        if (document is null)
            return;
        _document = document.Document;
        _edited = new TextSegmentCollection<TextSegment>(_document);
        _handled = new TextSegmentCollection<TextSegment>(_document);
        _document.Changed += OnChanged;
    }

    private void Detach()
    {
        _settle.Stop();
        _waitingAtCaret = false;
        if (_document is not null)
            _document.Changed -= OnChanged;
        _document = null;
        _edited = null;
        _handled = null;
    }

    private void OnChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (_applying || _edited is null || sender is not TextDocument document || !document.UndoStack.AcceptChanges)
            return;   // our own using, or undo/redo
        if (e.InsertionLength == 0 || e.InsertionLength == document.TextLength)
            return;   // a removal, or the whole text replaced (reloaded from disk)
        _edited.Add(new TextSegment { StartOffset = e.Offset, Length = e.InsertionLength });
    }

    private async Task RunAsync()
    {
        if (_running)
        {
            _runAgain = true;
            return;
        }
        _running = true;
        try
        {
            await AddOneUsingAsync();
        }
        finally
        {
            _running = false;
            if (_runAgain)
            {
                _runAgain = false;
                Settle();
            }
        }
    }

    private async Task AddOneUsingAsync()
    {
        _waitingAtCaret = false;
        if (_ctx.Active is not { LanguageId: LanguageIds.CSharp, IsReadOnly: false } document || _edited is not { Count: > 0 } edited
            || !_ctx.Settings.Features.AddMissingUsings || _ctx.Languages.ClientFor(document) is not { } client)
            return;

        if (IsCompletionOpen())
        {
            Settle();   // look again once it's closed
            return;
        }

        var text = document.Document;
        var caret = _ctx.Editor.CaretOffset;
        var candidates = new List<DiagnosticSegment>();
        foreach (var diagnostic in document.Diagnostics)
        {
            if (diagnostic.Severity != LspDiagnosticSeverity.Error || diagnostic.Length == 0
                || !MissingNameCodes.Contains(LspHelpers.DiagnosticCode(diagnostic.RawDiagnostic))
                || !edited.FindOverlappingSegments(diagnostic.StartOffset, diagnostic.Length).Any()
                || IsHandled(diagnostic))
                continue;
            if (caret >= diagnostic.StartOffset && caret <= diagnostic.EndOffset)
            {
                _waitingAtCaret = true;   // still being typed
                continue;
            }
            candidates.Add(diagnostic);
        }

        // One request per missing name: one using fixes every place it's used.
        var byName = candidates.GroupBy(d => text.GetText(d), StringComparer.Ordinal).Take(MaxNamesPerRound).ToList();
        if (byName.Count == 0)
            return;

        var version = text.Version;
        foreach (var name in byName)
        {
            var diagnostic = CodeActionController.ToLsp(document, name.First());
            IReadOnlyList<LspCodeAction> actions;
            try
            {
                actions = await client.CodeActionsAsync(document.Uri, CodeActionController.RangeOf(diagnostic), [diagnostic]);
            }
            catch (Exception)
            {
                continue;   // Roslyn busy or restarting: the next report tries again
            }

            if (!ReferenceEquals(_ctx.Active, document) || !Equals(text.Version, version))
                return;   // typed on meanwhile: the fixes are for text that's gone; the next report tries again
            // Plain "using Namespace;" only: Roslyn also offers "using static ...;" for a nested type of the same name
            // (File: System.IO, and System.Net.WebRequestMethods.File), which VS doesn't count as a rival.
            var usings = actions.Where(a => CodeActionController.IsQuickFix(a) && CodeActionController.IsAddUsing(a)
                                            && !a.Title.StartsWith("using static ", StringComparison.Ordinal)
                                            && !a.Title.Contains('=', StringComparison.Ordinal))
                .DistinctBy(a => a.Title, StringComparer.Ordinal).ToList();
            if (usings.Count != 1)
            {
                Forget(name);   // none, or a choice to make: Ctrl+. is for that
                continue;
            }

            if (await ApplyAsync(client, usings[0], text, version))
                Forget(name);
            return;   // one per round
        }
    }

    private async Task<bool> ApplyAsync(LspClient client, LspCodeAction action, TextDocument text, ITextSourceVersion version)
    {
        LspCodeAction resolved;
        try
        {
            resolved = client.SupportsCodeActionResolve ? await client.ResolveCodeActionAsync(action) : action;
        }
        catch (Exception)
        {
            return false;
        }

        if (IsCompletionOpen())
        {
            Settle();   // opened meanwhile: again once it's closed
            return false;
        }
        if (resolved.Edit is not { } edit || !Equals(text.Version, version))
            return false;
        _applying = true;
        try
        {
            return _edits.Apply(edit);
        }
        finally
        {
            _applying = false;
        }
    }

    // That name's been dealt with (fixed, or left for Ctrl+.): it isn't asked about again, so undoing the using, or the
    // name staying ambiguous, doesn't bring it back round. Other new names typed or pasted with it still count.
    private void Forget(IEnumerable<DiagnosticSegment> places)
    {
        if (_handled is null)
            return;
        foreach (var place in places)
            if (!IsHandled(place))
                _handled.Add(new TextSegment { StartOffset = place.StartOffset, Length = place.Length });
    }

    private bool IsHandled(DiagnosticSegment place)
        => _handled is not null
           && _handled.FindOverlappingSegments(place.StartOffset, place.Length)
               .Any(segment => segment.StartOffset == place.StartOffset && segment.Length == place.Length);
}
