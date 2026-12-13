using System;
using System.Collections.Generic;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Editor.CodeLens;

/// <summary>
/// A resolved code lens, anchored to its symbol (the anchor moves with edits until the lenses are fetched again).
/// </summary>
/// <param name="Author">Who last changed the member and when ("Kieron, 28 days ago"), shown after the title; null without Git.</param>
internal sealed record CodeLensItem(TextAnchor Anchor, string Title, LspCodeLens Lens, string? Author = null);

/// <summary>
/// Puts each code lens (<see cref="CodeLensControl"/>) in a band above the line it belongs to: the declaration's
/// line, or the first of the attribute lines above it ([ObservableProperty]...), from that line's indentation, as
/// Visual Studio does. The band isn't part of the line's text, so the caret, selection and highlights stay on the
/// code. Set <see cref="Items"/> and redraw the text view to change them.
/// </summary>
internal sealed class CodeLensBandProvider(Func<CodeLensItem, CodeLensControl> createControl) : ILineBandProvider
{
    // One control per lens for as long as the lenses last, so rebuilding a line (every keystroke on it) reuses it.
    private readonly Dictionary<CodeLensItem, CodeLensControl> _controls = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyList<CodeLensItem> _items = [];

    public IReadOnlyList<CodeLensItem> Items
    {
        get => _items;
        set
        {
            _items = value;
            _controls.Clear();
        }
    }

    public IEnumerable<LineBand> GetBands(VisualLine visualLine)
    {
        var document = visualLine.Document;
        var line = visualLine.FirstDocumentLine;
        // Several lenses on one line (rare): Roslyn gives one per member, so show the first.
        foreach (var item in _items)
        {
            if (item.Anchor.IsDeleted)
                continue;
            var offset = LensOffset(document, item);
            if (offset < line.Offset || offset > line.EndOffset)
                continue;
            if (!_controls.TryGetValue(item, out var control))
                _controls[item] = control = createControl(item);
            return [new LineBand(control.LensHeight, control: control, visualColumn: visualLine.GetVisualColumn(offset - line.Offset))];
        }
        return [];
    }

    /// <summary>Where the lens goes: after the indentation of the declaration's first line (attributes included).</summary>
    public static int LensOffset(TextDocument document, CodeLensItem item)
    {
        var line = document.GetLineByNumber(item.Anchor.Line);
        while (line.PreviousLine is { } previous && IsAttributeLine(document, previous))
            line = previous;
        return TextUtilities.GetLeadingWhitespace(document, line).EndOffset;
    }

    /// <summary>A line of only attributes ("[ObservableProperty]", "[Obsolete][Browsable(false)]"), not one with the
    /// declaration after them ("[ObservableProperty] private int _x;"): that's the declaration's own line.</summary>
    private static bool IsAttributeLine(TextDocument document, DocumentLine line)
    {
        var text = document.GetText(line).Trim();
        return text.StartsWith('[') && text.EndsWith(']');
    }

}
