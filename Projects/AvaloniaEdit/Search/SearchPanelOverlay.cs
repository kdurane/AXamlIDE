using Avalonia;
using Avalonia.Controls;

namespace AvaloniaEdit.Search
{
    /// <summary>
    /// A layer the search panel can draw on instead of inside the text area, so it stays above things the app
    /// lays over the editor (sticky scroll lines). It has no background: clicks outside the panel go through.
    /// Set <see cref="SearchPanel.Overlay"/> to use it.
    /// </summary>
    public class SearchPanelOverlay : Control
    {
        // Visual child only: the panel's logical parent stays the text area (styles, commands).
        internal void AddPanel(Visual panel)
        {
            VisualChildren.Add(panel);
            InvalidateMeasure();
        }

        internal void RemovePanel(Visual panel) => VisualChildren.Remove(panel);
    }
}
