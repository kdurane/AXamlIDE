using System.Collections.Generic;
using AvaloniaEdit.Rendering;
using AXamlIDE.Services.Git;

namespace AXamlIDE.Editor.Diff;

/// <summary>
/// The space a diff side leaves opposite the other side's added or removed lines (VS Code's diff does the same):
/// an empty band above a line, or below the last one (<see cref="LineBand"/>), so the text itself has no filler
/// lines and is the file as it is. Set <see cref="Layout"/>, then redraw the text view (and build the lines again:
/// DiffView's Side.Prime) to change them. DiffLineRenderer colours the bands.
/// </summary>
internal sealed class DiffSpacing : ILineBandProvider
{
    public DiffSideLayout Layout { get; set; } = DiffSideLayout.Plain(1);

    public IEnumerable<LineBand> GetBands(VisualLine visualLine)
    {
        var line = visualLine.FirstDocumentLine.LineNumber;
        var height = visualLine.TextView.DefaultLineHeight;
        if (Layout.SpaceAbove(line) is var above and > 0)
            yield return new LineBand(above * height);
        if (Layout.SpaceBelow(line) is var below and > 0)
            yield return new LineBand(below * height, isBelow: true);
    }

    public bool HasSpace(int line) => Layout.SpaceAbove(line) > 0 || Layout.SpaceBelow(line) > 0;
}
