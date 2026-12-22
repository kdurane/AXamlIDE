using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace AXamlIDE.Views;

/// <summary>
/// Lets one drag select across all the text blocks of a rendered Markdown body (paragraphs, headings, list items,
/// code blocks), not just the one it started in, and copies the whole selection (Ctrl+C or the Copy menu item).
///
/// Each block is its own <see cref="SelectableTextBlock"/>. The one pressed in keeps doing its own selecting; this
/// fills in the others: whole blocks in between, and part of the block under the pointer. Only one body has a
/// selection at a time.
/// </summary>
internal sealed class MarkdownSelection
{
    private static MarkdownSelection? _active;

    private readonly Control _body;
    private readonly IReadOnlyList<SelectableTextBlock> _blocks;
    private int _anchorBlock = -1;
    private int _anchorPosition;
    private bool _dragging;

    private MarkdownSelection(Control body, IReadOnlyList<SelectableTextBlock> blocks)
    {
        _body = body;
        _blocks = blocks;
        body.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        body.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        body.AddHandler(InputElement.PointerReleasedEvent, (_, _) => _dragging = false, RoutingStrategies.Bubble, handledEventsToo: true);
        body.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => _dragging = false, RoutingStrategies.Bubble, handledEventsToo: true);
        body.AddHandler(SelectableTextBlock.CopyingToClipboardEvent, OnCopying);
        body.AddHandler(InputElement.LostFocusEvent, OnLostFocus);
    }

    public static void Attach(Control body, IReadOnlyList<SelectableTextBlock> blocks)
    {
        if (blocks.Count > 1)
            _ = new MarkdownSelection(body, blocks);
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_active != this)
        {
            _active?.ClearAll(except: -1);
            _active = this;
        }
        var point = e.GetCurrentPoint(_body);
        var (block, position, inside) = BlockAt(point.Position);
        _dragging = point.Properties.IsLeftButtonPressed && inside && e.ClickCount == 1;
        if (!_dragging)
            return;
        _anchorBlock = block;
        _anchorPosition = position;
        ClearAll(except: block);
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging || _anchorBlock < 0)
            return;
        var (focus, position, _) = BlockAt(e.GetPosition(_body));
        if (focus == _anchorBlock)
        {
            ClearAll(except: _anchorBlock);   // back inside the block it started in: that block's own selection
            return;
        }

        var forward = focus > _anchorBlock;
        var (first, last) = forward ? (_anchorBlock, focus) : (focus, _anchorBlock);
        for (var i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];
            var length = TextOf(block).Length;
            if (i < first || i > last)
                Clear(block);
            else if (i == _anchorBlock)
                Select(block, _anchorPosition, forward ? length : 0);
            else if (i == focus)
                Select(block, forward ? 0 : length, position);
            else
                Select(block, 0, length);
        }
    }

    /// <summary>Ctrl+C or Copy in a block: the text of every selected block, not just that one's.</summary>
    private async void OnCopying(object? sender, RoutedEventArgs e)
    {
        var selected = _blocks.Where(block => block.SelectionStart != block.SelectionEnd).ToList();
        if (selected.Count < 2 || TopLevel.GetTopLevel(_body)?.Clipboard is not { } clipboard)
            return;
        e.Handled = true;
        var text = new StringBuilder();
        SelectableTextBlock? previous = null;
        foreach (var block in selected)
        {
            if (previous is not null)
                text.Append(IsParagraphLike(previous) || IsParagraphLike(block) ? "\n\n" : "\n");
            text.Append(block.SelectedText);
            previous = block;
        }
        await clipboard.SetTextAsync(text.ToString());
    }

    // Like a single block does: the selection goes when the text loses focus, unless its menu took the focus.
    private void OnLostFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is SelectableTextBlock block && block.ContextFlyout is not { IsOpen: true } && block.ContextMenu is not { IsOpen: true })
            ClearAll(except: -1);
    }

    private static bool IsParagraphLike(SelectableTextBlock block)
        => block.Classes.Any(name => name is "md-p" or "md-code-block" || name.StartsWith("md-h"));

    /// <summary>The block at a point (in the body), the text position there, and whether the point is on the block.</summary>
    private (int Block, int Position, bool Inside) BlockAt(Point point)
    {
        var above = -1;
        for (var i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];
            if (!block.IsEffectivelyVisible || block.TranslatePoint(default, _body) is not { } origin)
                continue;
            var bounds = new Rect(origin, block.Bounds.Size);
            if (bounds.Contains(point))
                return (i, HitTest(block, point - origin), true);
            if (bounds.Top <= point.Y)
                above = i;
        }
        // Between blocks: the end of the one above, or the start of the first.
        return above < 0 ? (0, 0, false) : (above, TextOf(_blocks[above]).Length, false);
    }

    private static int HitTest(SelectableTextBlock block, Point point)
        => block.TextLayout.HitTestPoint(point - new Point(block.Padding.Left, block.Padding.Top)).TextPosition;

    private static string TextOf(SelectableTextBlock block)
        => block.Inlines is { Count: > 0 } inlines ? inlines.Text ?? "" : block.Text ?? "";

    private static void Select(SelectableTextBlock block, int start, int end)
    {
        block.SelectionStart = start;
        block.SelectionEnd = end;
    }

    private static void Clear(SelectableTextBlock block)
    {
        if (block.SelectionStart != block.SelectionEnd)
            Select(block, 0, 0);
    }

    private void ClearAll(int except)
    {
        for (var i = 0; i < _blocks.Count; i++)
            if (i != except)
                Clear(_blocks[i]);
    }
}
