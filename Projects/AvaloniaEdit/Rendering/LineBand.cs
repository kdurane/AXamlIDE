using System.Collections.Generic;
using Avalonia.Controls;

namespace AvaloniaEdit.Rendering
{
    /// <summary>
    /// Space above or below a visual line's text, outside the text itself (what VS Code calls a view zone): a code
    /// lens above a declaration, or the gap a side-by-side diff leaves opposite the other side's lines. The line is
    /// taller by <see cref="Height"/>, but its text rows aren't: the caret, selection, current-line highlight and
    /// every <see cref="VisualYPosition"/> cover only the text. Clicks in a band go to the nearest text row (unless
    /// <see cref="Control"/> takes them).
    /// </summary>
    public sealed class LineBand
    {
        /// <param name="height">How tall the band is, in device-independent pixels.</param>
        /// <param name="isBelow">Below the line's text instead of above it.</param>
        /// <param name="control">Optional: shown in the band, as tall as it and as wide as it wants, from <paramref name="visualColumn"/>'s x (it scrolls with the text).</param>
        /// <param name="visualColumn">Where <paramref name="control"/> starts: the x of this column in the line's first text row.</param>
        public LineBand(double height, bool isBelow = false, Control control = null, int visualColumn = 0)
        {
            Height = height;
            IsBelow = isBelow;
            Control = control;
            VisualColumn = visualColumn;
        }

        public double Height { get; }
        public bool IsBelow { get; }
        public Control Control { get; }
        public int VisualColumn { get; }
    }

    /// <summary>
    /// Gives the <see cref="LineBand"/>s for a visual line, asked each time the line is built. Add to
    /// <see cref="TextView.LineBandProviders"/>; call <see cref="TextView.Redraw()"/> when the bands change.
    /// </summary>
    public interface ILineBandProvider
    {
        /// <summary>The bands for this line (its elements are built; its text rows aren't yet). Empty for none.</summary>
        IEnumerable<LineBand> GetBands(VisualLine visualLine);
    }
}
