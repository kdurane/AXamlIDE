using Avalonia;
using Avalonia.Controls;
using AvaloniaEdit.Rendering;
using AXamlIDE.Services.Git;

namespace AXamlIDE.Editor.Diff;

/// <summary>
/// The space a diff side leaves opposite the other side's added or removed lines (VS Code's diff does the same):
/// an empty band above a line, or below the last one, so the text itself has no filler lines and is the file as
/// it is. An inline object with no width at the line's start, as tall as the bands plus the line, its baseline
/// past the band above (see <see cref="ILineBand"/>). DiffLineRenderer colours the bands.
/// </summary>
internal sealed class DiffSpacer : Control, ILineBand
{
    private readonly double _lineHeight;

    public DiffSpacer(TextView textView, double above, double below)
    {
        Above = above;
        Below = below;
        _lineHeight = textView.DefaultLineHeight;
        IsHitTestVisible = false;
        TextBlock.SetBaselineOffset(this, above + textView.DefaultBaseline);
    }

    public double Above { get; }
    public double Below { get; }

    protected override Size MeasureOverride(Size availableSize) => new(0, Above + _lineHeight + Below);
}

/// <summary>
/// Puts a <see cref="DiffSpacer"/> at the start of each line <see cref="Layout"/> leaves space around. Set the
/// layout, then redraw the text view (and build the lines again: DiffView's Side.Prime) to change them.
/// </summary>
internal sealed class DiffSpacerGenerator : VisualLineElementGenerator
{
    public DiffSideLayout Layout { get; set; } = DiffSideLayout.Plain(1);

    public override int GetFirstInterestedOffset(int startOffset)
    {
        var line = CurrentContext.VisualLine.FirstDocumentLine;
        return startOffset <= line.Offset && HasSpace(line.LineNumber) ? line.Offset : -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        var line = CurrentContext.Document.GetLineByOffset(offset);
        if (!HasSpace(line.LineNumber))
            return null;
        var textView = CurrentContext.TextView;
        var height = textView.DefaultLineHeight;
        return new InlineObjectElement(0, new DiffSpacer(textView,
            Layout.SpaceAbove(line.LineNumber) * height, Layout.SpaceBelow(line.LineNumber) * height));
    }

    public bool HasSpace(int line) => Layout.SpaceAbove(line) > 0 || Layout.SpaceBelow(line) > 0;
}
