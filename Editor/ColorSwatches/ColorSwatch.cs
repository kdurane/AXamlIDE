using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using AXamlIDE.Editor.CodeLens;
using AXamlIDE.Services.ColorValues;
using AXamlIDE.Views;

namespace AXamlIDE.Editor.ColorSwatches;

/// <summary>
/// The small square before a colour in the code. See-through colours are drawn over a checkerboard, so their
/// alpha shows. Clicking it opens the colour picker for that colour.
/// </summary>
internal sealed class ColorSwatch : Control, ICustomHitTest
{
    private readonly TextView _textView;
    private readonly Action<ColorSwatch> _clicked;
    private readonly double _size;
    private readonly double _lineHeight;
    private readonly double _baseline;

    public ColorSwatch(DocumentLine line, ColorLiteral color, TextView textView, double fontSize, Action<ColorSwatch> clicked)
    {
        _textView = textView;
        Line = line;
        Color = color;
        _clicked = clicked;
        _size = Math.Round(fontSize * 0.8);
        _lineHeight = textView.DefaultLineHeight;
        _baseline = textView.DefaultBaseline;

        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, "Pick a colour");
        TextBlock.SetBaselineOffset(this, _baseline);
        ClipToBounds = false;   // drawn lower than its bounds on a line with a code lens (see CodeLensSpace.CodeBaseline)
    }

    /// <summary>The line and colour it was made for (the column is <see cref="ColorLiteral.Start"/>).</summary>
    public DocumentLine Line { get; }
    public ColorLiteral Color { get; }

    protected override Size MeasureOverride(Size availableSize) => new(_size + 4, _lineHeight);

    /// <summary>Where the code is in this control: the whole of it, or below the band on a line with a code lens.</summary>
    private double CodeTop => CodeLensSpace.CodeBaseline(_textView, this) - _baseline;

    /// <summary>The bottom of the code row, where the colour picker opens.</summary>
    public double CodeBottom => CodeTop + _lineHeight;

    private Rect Box() => new(0, Math.Round(CodeTop + (_lineHeight - _size) / 2), _size, _size);

    /// <summary>Clicks and the hand cursor go by the code row the square is drawn in, not the lens band above it.</summary>
    public bool HitTest(Point point) => new Rect(0, CodeTop, _size + 4, _lineHeight).Contains(point);

    public override void Render(DrawingContext context)
    {
        var box = Box();
        var (a, r, g, b) = (Color.Color.A, Color.Color.R, Color.Color.G, Color.Color.B);

        if (a < 255)
        {
            context.FillRectangle(Brushes.White, box);
            var cell = _size / 2;
            context.FillRectangle(Brushes.LightGray, new Rect(box.X, box.Y, cell, cell));
            context.FillRectangle(Brushes.LightGray, new Rect(box.X + cell, box.Y + cell, cell, cell));
        }

        context.FillRectangle(new SolidColorBrush(Avalonia.Media.Color.FromArgb(a, r, g, b)), box);
        // A muted outline (the folding chevrons' colour), so white and black swatches show on any theme.
        context.DrawRectangle(new Pen(ThemeBrushes.Get("FoldingMarkerForegroundBrush") ?? Brushes.Gray), box.Deflate(0.5));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        e.Handled = true;   // not a caret move
        _clicked(this);
    }
}
