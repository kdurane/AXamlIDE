using System;
using AvaloniaEdit.Document;
using AXamlIDE.Models;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Editor;

/// <summary>
/// Linked tag editing in AXAML, as VS Code and Rider do it: typing in (or deleting from) a tag's name makes the same
/// change to the name in its pair, so &lt;TextBlock&gt;...&lt;/TextBlock&gt; becomes
/// &lt;SelectableTextBlock&gt;...&lt;/SelectableTextBlock&gt; whichever of the two you edit.
///
/// The edit can't be copied while the document is raising its change events (AvaloniaEdit refuses changes then), so
/// it's noted in <see cref="TextDocument.Changing"/> and made in <see cref="TextDocument.UpdateFinished"/>, joined to
/// the typing's undo step so one Ctrl+Z takes back both. Once a pair is found its two names are followed with anchors,
/// so the link holds while a name is briefly empty (all of it deleted before typing the new one).
/// </summary>
public sealed class LinkedTagController
{
    private readonly EditorContext _ctx;
    private OpenDocument? _open;
    private TextDocument? _hooked;

    /// <summary>The linked pair: the start and end of each name.</summary>
    private (TextAnchor Start, TextAnchor End)? _a, _b;

    /// <summary>The copy waiting for the update to finish: where in the other name, what to remove, what to put in.</summary>
    private (TextAnchor OtherStart, int Into, int RemovalLength, string Inserted)? _pending;

    /// <summary>Changes so far in this update. With more than one (a code action, a reformat) none is copied.</summary>
    private int _changes;

    private bool _mirroring;

    public LinkedTagController(EditorContext ctx)
    {
        _ctx = ctx;
        ctx.Detaching += _ => Unhook();
        ctx.Attached += doc =>
        {
            _open = doc;
            _hooked = doc?.Document;
            if (_hooked is null)
                return;
            _hooked.Changing += OnChanging;
            _hooked.UpdateFinished += OnUpdateFinished;
        };
    }

    private void Unhook()
    {
        if (_hooked is not null)
        {
            _hooked.Changing -= OnChanging;
            _hooked.UpdateFinished -= OnUpdateFinished;
        }
        _hooked = null;
        _open = null;
        Forget();
    }

    private void Forget()
    {
        _a = _b = null;
        _pending = null;
        _changes = 0;
    }

    private void OnChanging(object? sender, DocumentChangeEventArgs e)
    {
        if (_mirroring || _hooked is not { } document)
            return;
        if (_open?.LanguageId != LanguageIds.Axaml || !_ctx.Settings.Features.LinkedXamlTagEditing
            || !document.UndoStack.AcceptChanges)   // undo and redo put back both names themselves
        {
            Forget();
            return;
        }
        if (++_changes > 1)
        {
            _pending = null;
            return;
        }

        var from = e.Offset;
        var to = e.Offset + e.RemovalLength;
        var inserted = e.InsertionLength > 0 ? e.InsertedText.Text : "";
        foreach (var c in inserted)
            if (!NameChars.IsNameChar(c))
            {
                _a = _b = null;   // a space, '>' and so on: the name is finished
                return;
            }

        if (!(Within(_a, from, to) && Linked(document)) && !(Within(_b, from, to) && Linked(document)))
            FindPair(document, from, to);

        if (Within(_a, from, to))
            _pending = (_b!.Value.Start, from - _a!.Value.Start.Offset, e.RemovalLength, inserted);
        else if (Within(_b, from, to))
            _pending = (_a!.Value.Start, from - _b!.Value.Start.Offset, e.RemovalLength, inserted);
    }

    private void OnUpdateFinished(object? sender, EventArgs e)
    {
        if (_mirroring || _hooked is not { } document)
            return;
        var pending = _pending;
        _pending = null;
        _changes = 0;
        if (pending is not { } copy || copy.OtherStart.IsDeleted)
            return;

        var at = copy.OtherStart.Offset + copy.Into;
        if (at + copy.RemovalLength > document.TextLength)
            return;
        _mirroring = true;
        try
        {
            document.UndoStack.StartContinuedUndoGroup();
            document.Replace(at, copy.RemovalLength, copy.Inserted);
        }
        finally
        {
            document.UndoStack.EndUndoGroup();
            _mirroring = false;
        }
    }

    /// <summary>The change lies in the name (its ends included).</summary>
    private static bool Within((TextAnchor Start, TextAnchor End)? name, int from, int to)
        => name is { Start.IsDeleted: false, End.IsDeleted: false } n && n.Start.Offset <= from && to <= n.End.Offset;

    /// <summary>The pair being followed still reads the same in both tags.</summary>
    private bool Linked(TextDocument document)
        => _a is { } a && _b is { } b
           && document.GetText(a.Start.Offset, a.End.Offset - a.Start.Offset)
           == document.GetText(b.Start.Offset, b.End.Offset - b.Start.Offset);

    private void FindPair(TextDocument document, int from, int to)
    {
        _a = _b = null;
        var text = document.Text;
        if (XamlTagClosing.TagNameAt(text, from, to) is not { } name
            || XamlTagClosing.PairedTagName(text, name.Start, name.Length, name.IsEnd) is not { } other)
            return;
        _a = Anchors(document, name.Start, name.Length);
        _b = Anchors(document, other.Start, other.Length);
    }

    /// <summary>Anchors around a name that take in what's typed at either end of it.</summary>
    private static (TextAnchor Start, TextAnchor End) Anchors(TextDocument document, int start, int length)
    {
        var startAnchor = document.CreateAnchor(start);
        startAnchor.MovementType = AnchorMovementType.BeforeInsertion;
        startAnchor.SurviveDeletion = true;
        var endAnchor = document.CreateAnchor(start + length);
        endAnchor.MovementType = AnchorMovementType.AfterInsertion;
        endAnchor.SurviveDeletion = true;
        return (startAnchor, endAnchor);
    }
}
