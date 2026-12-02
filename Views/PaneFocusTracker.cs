using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;

namespace AXamlIDE.Views;

/// <summary>
/// Visual Studio's focused pane: the document or tool dock holding the keyboard focus gets the .paneFocus class,
/// which colours its frame (Styles/DockStyles.axaml). One pane across all windows (the main one and the floating
/// ones). Focus going somewhere outside the panes (a menu, a popup, the title bar) leaves the last pane marked.
/// </summary>
public static class PaneFocusTracker
{
    public const string FocusClass = "paneFocus";

    private static TemplatedControl? _focused;

    /// <summary>Follow focus inside this window.</summary>
    public static void AttachTo(TopLevel window)
        => window.AddHandler(InputElement.GotFocusEvent, OnGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);

    private static void OnGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not Visual source)
            return;
        foreach (var visual in source.GetSelfAndVisualAncestors())
        {
            if (visual is DocumentDockControl or ToolDockControl)
            {
                Mark((TemplatedControl)visual);
                return;
            }
        }
    }

    private static void Mark(TemplatedControl pane)
    {
        if (ReferenceEquals(pane, _focused))
            return;
        _focused?.Classes.Remove(FocusClass);
        _focused = pane;
        pane.Classes.Add(FocusClass);
    }
}
