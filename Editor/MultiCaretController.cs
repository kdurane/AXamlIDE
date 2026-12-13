using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Utils;
using AXamlIDE.Editor.Highlighting;
using AXamlIDE.Shell;

namespace AXamlIDE.Editor;

/// <summary>
/// Multiple carets, as VS Code and Visual Studio have them (AvaloniaEdit has one caret). The editor's own caret and
/// selection stay the main one; the others are kept here as anchors in the document, so they move with edits, and
/// drawn beside ours (<see cref="CaretRenderer"/>, <see cref="SelectionRenderer"/>).
///
/// Adding them: Alt+click (VS Code; Ctrl+Alt+click as in VS works too), Add Next Match (Ctrl+D / Shift+Alt+.), Select
/// All Matches (Ctrl+Shift+L / Shift+Alt+;), Add Caret Above/Below (Ctrl+Alt+Up/Down), Add Carets to Line Ends
/// (Shift+Alt+I). While there's more than one: typing, Backspace, Delete, Enter, Tab, the arrow keys (with Shift and
/// Ctrl), Home and End act at every caret, as one undo step; Copy, Cut and Paste take a line per caret. Escape or a
/// plain click goes back to one. Keys not listed here act on the main caret only. Off with Features.MultipleCarets.
/// </summary>
public sealed class MultiCaretController : IBackgroundRenderer
{
    /// <summary>An extra caret: where it is and the other end of its selection (the same when nothing's selected).</summary>
    private sealed record Extra(TextAnchor Position, TextAnchor Anchor);

    /// <summary>A caret by offsets, the main one or an extra, while an action works on them all.</summary>
    private readonly record struct Spot(int Position, int Anchor, bool IsMain)
    {
        public int Start => Math.Min(Position, Anchor);
        public int End => Math.Max(Position, Anchor);
        public bool HasSelection => Position != Anchor;
    }

    private readonly EditorContext _ctx;
    private readonly SelectionRenderer _selection;
    private readonly List<Extra> _extras = [];
    private bool _wholeWordSearch;   // Add Next Match started from a word (not a selection): match whole words

    public MultiCaretController(EditorContext ctx, SelectionRenderer selection)
    {
        _ctx = ctx;
        _selection = selection;
        var textArea = ctx.Editor.TextArea;
        textArea.TextView.BackgroundRenderers.Add(this);
        textArea.TextView.BackgroundRenderers.Add(new SelectionLayer(this));
        textArea.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        textArea.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);
        textArea.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        textArea.SelectionChanged += (_, _) =>
        {
            // A box selection (Alt+drag) is AvaloniaEdit's own kind of many carets. Alt+click leaves an empty one.
            if (textArea.Selection is RectangleSelection { IsEmpty: false } box && box.Length > 0)
                Clear();
        };
        ctx.Detaching += _ => Clear();
        ctx.FeaturesChanged += () =>
        {
            if (!IsOn)
                Clear();
        };
    }

    private bool IsOn => _ctx.Settings.Features.MultipleCarets;
    private TextArea TextArea => _ctx.Editor.TextArea;
    private TextDocument? Document => _ctx.Editor.Document;

    /// <summary>More than one caret.</summary>
    public bool IsActive => _extras.Count > 0;

    public void Clear()
    {
        if (_extras.Count == 0)
            return;
        _extras.Clear();
        Redraw();
    }

    // ------------------------------------------------------------------ commands

    /// <summary>
    /// Add Next Match: with nothing selected, select the word at the caret (VS Code's first Ctrl+D); then each time,
    /// select the next copy of the selected text after the last caret (round from the top) with a caret of its own.
    /// </summary>
    public void AddNextMatch()
    {
        if (!IsOn || Document is not { } document)
            return;
        var main = Main();
        if (!main.HasSelection)
        {
            if (WordAt(document, main.Position) is not { } word)
                return;
            _wholeWordSearch = true;
            SetMain(new Spot(word.End, word.Start, true));
            return;
        }
        if (!IsActive)
            _wholeWordSearch = IsWholeWord(document, main.Start, main.End);

        var needle = document.GetText(main.Start, main.End - main.Start);
        var spots = Spots();
        var taken = spots.Select(s => (s.Start, s.End)).ToHashSet();
        var from = spots.Max(s => s.End);
        foreach (var start in Matches(document, needle, from, wrap: true))
        {
            if (taken.Contains((start, start + needle.Length)))
                continue;
            _extras.Add(NewExtra(document, main));
            SetMain(new Spot(start + needle.Length, start, true));
            _ctx.Status($"{_extras.Count + 1} carets. Escape goes back to one.");
            return;
        }
        _ctx.Status("No more matches.");
    }

    /// <summary>Select All Matches: a caret on every copy of the selection (or of the word at the caret).</summary>
    public void SelectAllMatches()
    {
        if (!IsOn || Document is not { } document)
            return;
        var main = Main();
        if (!main.HasSelection)
        {
            if (WordAt(document, main.Position) is not { } word)
                return;
            main = new Spot(word.End, word.Start, true);
            _wholeWordSearch = true;
        }
        else
            _wholeWordSearch = IsWholeWord(document, main.Start, main.End);

        var needle = document.GetText(main.Start, main.End - main.Start);
        var starts = Matches(document, needle, 0, wrap: false).ToList();
        _extras.Clear();
        foreach (var start in starts.Where(s => s != main.Start))
            _extras.Add(NewExtra(document, new Spot(start + needle.Length, start, false)));
        SetMain(main);
        _ctx.Status($"{starts.Count} matches selected. Escape goes back to one caret.");
    }

    /// <summary>Add Caret Above / Below: a caret on the line above the top one (or below the bottom one), same column.</summary>
    public void AddCaret(bool above)
    {
        if (!IsOn || Document is not { } document)
            return;
        var spots = Spots();
        var edge = above ? spots.MinBy(s => s.Position) : spots.MaxBy(s => s.Position);
        var location = document.GetLocation(edge.Position);
        var lineNumber = location.Line + (above ? -1 : 1);
        if (lineNumber < 1 || lineNumber > document.LineCount)
            return;
        var line = document.GetLineByNumber(lineNumber);
        var offset = line.Offset + Math.Min(location.Column - 1, line.Length);
        _extras.Add(NewExtra(document, Main()));
        SetMain(new Spot(offset, offset, true));
    }

    /// <summary>Add Carets to Line Ends: a caret at the end of every line the selection covers (VS Code's Shift+Alt+I).</summary>
    public void AddCaretsToLineEnds()
    {
        if (!IsOn || Document is not { } document)
            return;
        var main = Main();
        if (!main.HasSelection)
            return;
        var first = document.GetLineByOffset(main.Start).LineNumber;
        var last = document.GetLineByOffset(main.End).LineNumber;
        if (last > first && document.GetLineByNumber(last).Offset == main.End)
            last--;   // a selection ending at a line's start doesn't take that line
        _extras.Clear();
        for (var n = first; n < last; n++)
        {
            var end = document.GetLineByNumber(n).EndOffset;
            _extras.Add(NewExtra(document, new Spot(end, end, false)));
        }
        var lastEnd = document.GetLineByNumber(last).EndOffset;
        SetMain(new Spot(lastEnd, lastEnd, true));
    }

    /// <summary>Edit &gt; Copy with several carets: their selections, a line each. False when it's the editor's to do.</summary>
    public bool Copy()
    {
        if (!IsActive || Document is not { } document || SelectedTexts(document) is not { } text)
            return false;
        SetClipboardAsync(text).Forget();
        return true;
    }

    public bool Cut()
    {
        if (!IsActive || Document is not { } document || SelectedTexts(document) is not { } text)
            return false;
        SetClipboardAsync(text).Forget();
        Edit(spot => (spot.Start, spot.End, ""));
        return true;
    }

    /// <summary>Paste with several carets: a line each when the clipboard has one per caret, else all of it at each.</summary>
    public bool Paste()
    {
        if (!IsActive)
            return false;
        PasteAsync().Forget();
        return true;
    }

    private async Task PasteAsync()
    {
        if (TopLevel.GetTopLevel(_ctx.Editor)?.Clipboard is not { } clipboard
            || await ClipboardExtensions.TryGetTextAsync(clipboard) is not { Length: > 0 } text || !IsActive)
            return;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var count = _extras.Count + 1;
        if (lines.Length == count + 1 && lines[^1].Length == 0)
            lines = lines[..^1];   // copied with a line break after the last
        var index = 0;
        var perCaret = lines.Length == count;
        Edit(spot => (spot.Start, spot.End, perCaret ? lines[index++] : text));
    }

    private string? SelectedTexts(TextDocument document)
    {
        var spots = Spots().Where(s => s.HasSelection).OrderBy(s => s.Start).ToList();
        return spots.Count == 0
            ? null
            : string.Join(Environment.NewLine, spots.Select(s => document.GetText(s.Start, s.End - s.Start)));
    }

    private async Task SetClipboardAsync(string text)
    {
        if (TopLevel.GetTopLevel(_ctx.Editor)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    }

    // ------------------------------------------------------------------ input

    private void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (!IsActive || string.IsNullOrEmpty(e.Text) || TextArea.IsReadOnly)
            return;
        var text = e.Text;
        Edit(spot => (spot.Start, spot.End, text));
        e.Handled = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsActive || Document is not { } document)
            return;
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var word = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var plain = (e.KeyModifiers & ~(KeyModifiers.Shift | KeyModifiers.Control)) == KeyModifiers.None;
        if (!plain)
            return;

        switch (e.Key)
        {
            case Key.Escape when !shift && !word:
                Clear();
                break;
            case Key.Back when !TextArea.IsReadOnly:
                Edit(spot => spot.HasSelection ? (spot.Start, spot.End, "")
                    : (Step(document, spot.Position, back: true, word), spot.Position, ""));
                break;
            case Key.Delete when !TextArea.IsReadOnly:
                Edit(spot => spot.HasSelection ? (spot.Start, spot.End, "")
                    : (spot.Position, Step(document, spot.Position, back: false, word), ""));
                break;
            case Key.Enter when !shift && !word && !TextArea.IsReadOnly:
                Edit(spot => (spot.Start, spot.End, NewLine(document, spot.Start)));
                break;
            case Key.Tab when !shift && !word && !TextArea.IsReadOnly:
                var indent = _ctx.Editor.Options.IndentationString;
                Edit(spot => (spot.Start, spot.End, indent));
                break;
            case Key.Left:
                Move(spot => !shift && spot.HasSelection ? spot.Start : Step(document, spot.Position, back: true, word), shift);
                break;
            case Key.Right:
                Move(spot => !shift && spot.HasSelection ? spot.End : Step(document, spot.Position, back: false, word), shift);
                break;
            case Key.Up when !word:
                Move(spot => LineStep(document, spot.Position, -1), shift);
                break;
            case Key.Down when !word:
                Move(spot => LineStep(document, spot.Position, +1), shift);
                break;
            case Key.Home when !word:
                Move(spot => SmartHome(document, spot.Position), shift);
                break;
            case Key.End when !word:
                Move(spot => document.GetLineByOffset(spot.Position).EndOffset, shift);
                break;
            case Key.C when word && !shift:
                if (!Copy())
                    return;
                break;
            case Key.X when word && !shift:
                if (!Cut())
                    return;
                break;
            case Key.V when word && !shift:
                Paste();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>
    /// A plain click goes back to one caret. Alt+click (or Ctrl+Alt+click) adds one: AvaloniaEdit moves its caret to
    /// the click (starting a box selection with no size), and once it has, the caret from before becomes an extra
    /// one. Alt+click on an existing caret takes it away, as in VS Code. Dragging on makes AvaloniaEdit's box
    /// selection, which clears the extra carets again.
    /// </summary>
    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(TextArea).Properties.IsLeftButtonPressed)
            return;
        if (!IsOn || !e.KeyModifiers.HasFlag(KeyModifiers.Alt) || e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.ClickCount > 1)
        {
            Clear();
            return;
        }
        var before = Main();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => AddClickedCaret(before));
    }

    private void AddClickedCaret(Spot before)
    {
        if (Document is not { } document)
            return;
        var clicked = TextArea.Caret.Offset;
        if (clicked == before.Position)
            return;
        TextArea.ClearSelection();
        if (_extras.FirstOrDefault(x => x.Position.Offset == clicked) is { } existing)
        {
            _extras.Remove(existing);   // Alt+click on a caret: take it off, the main one stays where it was
            SetMain(before);
            return;
        }
        _extras.Add(NewExtra(document, before));
        Redraw();
    }

    // ------------------------------------------------------------------ doing it at every caret

    /// <summary>
    /// Replace a range at every caret (as one undo step) and put each caret after its replacement. Ranges that
    /// overlap (two carets in one selection) are done once.
    /// </summary>
    private void Edit(Func<Spot, (int Start, int End, string Text)> change)
    {
        if (Document is not { } document)
            return;
        var edits = Spots()
            .Select(spot => (Spot: spot, Change: change(spot)))
            .Select(x => (x.Spot.IsMain, Start: Math.Clamp(Math.Min(x.Change.Start, x.Change.End), 0, document.TextLength),
                End: Math.Clamp(Math.Max(x.Change.Start, x.Change.End), 0, document.TextLength), x.Change.Text))
            .OrderBy(x => x.Start)
            .ToList();
        var kept = new List<(bool IsMain, int Start, int End, string Text)>();
        foreach (var edit in edits)
        {
            if (kept.Count > 0 && edit.Start < kept[^1].End)
            {
                kept[^1] = kept[^1] with { IsMain = kept[^1].IsMain || edit.IsMain, End = Math.Max(kept[^1].End, edit.End) };
                continue;
            }
            kept.Add(edit);
        }

        document.BeginUpdate();
        try
        {
            foreach (var edit in Enumerable.Reverse(kept))
                document.Replace(edit.Start, edit.End - edit.Start, edit.Text);
        }
        finally
        {
            document.EndUpdate();
        }

        // Where each caret ends up: after its own text, moved by everything replaced before it.
        var delta = 0;
        var after = new List<Spot>();
        foreach (var edit in kept)
        {
            var position = edit.Start + delta + edit.Text.Length;
            after.Add(new Spot(position, position, edit.IsMain));
            delta += edit.Text.Length - (edit.End - edit.Start);
        }
        SetAll(document, after);
    }

    /// <summary>Move every caret; with Shift its selection grows from where it started.</summary>
    private void Move(Func<Spot, int> to, bool extend)
    {
        if (Document is not { } document)
            return;
        var moved = Spots().Select(spot =>
        {
            var position = Math.Clamp(to(spot), 0, document.TextLength);
            return new Spot(position, extend ? spot.Anchor : position, spot.IsMain);
        }).ToList();
        SetAll(document, moved);
    }

    private void SetAll(TextDocument document, List<Spot> spots)
    {
        var distinct = spots.DistinctBy(s => (s.Position, s.Anchor)).ToList();
        var main = distinct.FirstOrDefault(s => s.IsMain);
        if (!main.IsMain)
            main = distinct[^1] with { IsMain = true };
        _extras.Clear();
        foreach (var spot in distinct.Where(s => s != main && s.Position != main.Position))
            _extras.Add(NewExtra(document, spot));
        SetMain(main);
    }

    /// <summary>Every caret: the main one first.</summary>
    private List<Spot> Spots()
    {
        var spots = new List<Spot> { Main() };
        foreach (var extra in _extras)
            if (!extra.Position.IsDeleted)
                spots.Add(new Spot(extra.Position.Offset, extra.Anchor.IsDeleted ? extra.Position.Offset : extra.Anchor.Offset, false));
        return spots;
    }

    private Spot Main()
    {
        var caret = TextArea.Caret.Offset;
        if (TextArea.Selection.IsEmpty || TextArea.Selection is RectangleSelection)
            return new Spot(caret, caret, true);
        var segment = TextArea.Selection.SurroundingSegment;
        var anchor = caret == segment.Offset ? segment.EndOffset : segment.Offset;
        return new Spot(caret, anchor, true);
    }

    private void SetMain(Spot spot)
    {
        TextArea.Caret.Offset = spot.Position;
        if (spot.HasSelection)
            TextArea.Selection = Selection.Create(TextArea, spot.Anchor, spot.Position);
        else
            TextArea.ClearSelection();
        TextArea.Caret.BringCaretToView();
        Redraw();
    }

    private static Extra NewExtra(TextDocument document, Spot spot)
    {
        var position = document.CreateAnchor(spot.Position);
        position.MovementType = AnchorMovementType.AfterInsertion;
        position.SurviveDeletion = true;
        var anchor = document.CreateAnchor(spot.Anchor);
        anchor.MovementType = spot.Anchor <= spot.Position ? AnchorMovementType.BeforeInsertion : AnchorMovementType.AfterInsertion;
        anchor.SurviveDeletion = true;
        return new Extra(position, anchor);
    }

    // ------------------------------------------------------------------ positions

    /// <summary>One character (a line break counts as one) or one word back or forward.</summary>
    private static int Step(TextDocument document, int offset, bool back, bool word)
    {
        var direction = back ? LogicalDirection.Backward : LogicalDirection.Forward;
        var mode = word ? CaretPositioningMode.WordStartOrSymbol : CaretPositioningMode.Normal;
        var next = TextUtilities.GetNextCaretPosition(document, offset, direction, mode);
        if (next >= 0)
            return next;
        return back ? 0 : document.TextLength;
    }

    private static int LineStep(TextDocument document, int offset, int lines)
    {
        var location = document.GetLocation(offset);
        var number = Math.Clamp(location.Line + lines, 1, document.LineCount);
        var line = document.GetLineByNumber(number);
        return line.Offset + Math.Min(location.Column - 1, line.Length);
    }

    /// <summary>Home: to the line's first non-blank character, or to its very start when already there.</summary>
    private static int SmartHome(TextDocument document, int offset)
    {
        var line = document.GetLineByOffset(offset);
        var indent = TextUtilities.GetLeadingWhitespace(document, line).EndOffset;
        return offset == indent ? line.Offset : indent;
    }

    /// <summary>A line break and the indentation of the line it's typed on.</summary>
    private static string NewLine(TextDocument document, int offset)
    {
        var line = document.GetLineByOffset(offset);
        var indent = TextUtilities.GetLeadingWhitespace(document, line);
        var keep = document.GetText(indent.Offset, Math.Min(indent.Length, offset - line.Offset));
        return TextUtilities.GetNewLineFromDocument(document, line.LineNumber) + keep;
    }

    private static (int Start, int End)? WordAt(TextDocument document, int offset)
    {
        var start = offset;
        while (start > 0 && IsWordChar(document.GetCharAt(start - 1)))
            start--;
        var end = offset;
        while (end < document.TextLength && IsWordChar(document.GetCharAt(end)))
            end++;
        return end > start ? (start, end) : null;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static bool IsWholeWord(TextDocument document, int start, int end)
        => (start == 0 || !IsWordChar(document.GetCharAt(start - 1)))
           && (end >= document.TextLength || !IsWordChar(document.GetCharAt(end)))
           && Enumerable.Range(start, end - start).All(i => IsWordChar(document.GetCharAt(i)));

    /// <summary>Where the text occurs, from <paramref name="from"/> on (then from the top, with wrap), case-sensitive.</summary>
    private IEnumerable<int> Matches(TextDocument document, string needle, int from, bool wrap)
    {
        if (needle.Length == 0)
            yield break;
        var text = document.Text;
        foreach (var (start, stop) in wrap ? new[] { (from, text.Length), (0, from) } : [(from, text.Length)])
        {
            var i = start;
            while ((i = text.IndexOf(needle, i, StringComparison.Ordinal)) >= 0 && i < stop)
            {
                if (!_wholeWordSearch || IsWholeWord(document, i, i + needle.Length))
                    yield return i;
                i++;
            }
        }
    }

    // ------------------------------------------------------------------ drawing

    public KnownLayer Layer => KnownLayer.Caret;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_extras.Count == 0 || !textView.VisualLinesValid || Document is not { } document)
            return;
        var pixel = PixelSnapHelpers.GetPixelSize(textView);

        if (textView.GetValue(TextBlock.ForegroundProperty) is not { } brush)
            return;
        foreach (var extra in _extras.Where(x => !x.Position.IsDeleted))
        {
            var location = document.GetLocation(extra.Position.Offset);
            if (textView.GetVisualLine(location.Line) is null)
                continue;   // off screen (building its line mid-render isn't allowed: see CaretRenderer)
            var position = new TextViewPosition(location);
            var top = textView.GetVisualPosition(position, VisualYPosition.LineTop) - textView.ScrollOffset;
            var bottom = textView.GetVisualPosition(position, VisualYPosition.LineBottom) - textView.ScrollOffset;
            var rect = new Rect(top.X, top.Y, 1, bottom.Y - top.Y);
            drawingContext.FillRectangle(brush, PixelSnapHelpers.Round(LineBands.Trim(textView, rect), pixel));
        }
    }

    /// <summary>The extra carets' selections, drawn under the text like the main one (<see cref="SelectionRenderer"/>).</summary>
    private sealed class SelectionLayer(MultiCaretController owner) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (owner._extras.Count == 0 || !textView.VisualLinesValid || owner._selection.Brush is not { } selectionBrush)
                return;
            var builder = new BackgroundGeometryBuilder { AlignToWholePixels = true, CornerRadius = owner.TextArea.SelectionCornerRadius };
            foreach (var extra in owner._extras.Where(x => !x.Position.IsDeleted && x.Position.Offset != x.Anchor.Offset))
            {
                var start = Math.Min(extra.Position.Offset, extra.Anchor.Offset);
                var end = Math.Max(extra.Position.Offset, extra.Anchor.Offset);
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = start, EndOffset = end }))
                    builder.AddRectangle(textView, LineBands.Trim(textView, rect));
            }
            if (builder.CreateGeometry() is { } geometry)
                drawingContext.DrawGeometry(selectionBrush, null, geometry);
        }
    }

    private void Redraw()
    {
        TextArea.TextView.InvalidateLayer(KnownLayer.Caret);
        TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }
}
