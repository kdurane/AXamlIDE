using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace AXamlIDE.PreviewHook;

/// <summary>
/// Remembers what the user changed in the preview (selected tab, scroll position, expanded expanders...) and puts it
/// back on the matching control when the host loads the updated XAML into a new window. Controls are matched by their
/// path through the visual tree. A value the XAML itself changed since last time wins over the remembered one.
/// </summary>
internal static class PreviewState
{
    private sealed class Entry
    {
        public object? Loaded;   // the value the control had from its XAML when it loaded
        public object? Current;  // the value the user left it at
    }

    private static readonly (Type Owner, AvaloniaProperty Property)[] Remembered =
    [
        (typeof(SelectingItemsControl), SelectingItemsControl.SelectedIndexProperty),
        (typeof(ScrollViewer), ScrollViewer.OffsetProperty),
        (typeof(Expander), Expander.IsExpandedProperty),
        (typeof(ToggleButton), ToggleButton.IsCheckedProperty),
        (typeof(SplitView), SplitView.IsPaneOpenProperty),
    ];

    private static readonly Dictionary<string, Entry> Entries = new();

    public static void Register()
    {
        foreach (var (owner, property) in Remembered)
            property.Changed.AddClassHandler<Control>((control, e) => StartupHook.Guard(() => OnChanged(control, property, e.NewValue)));
        Control.LoadedEvent.AddClassHandler<Control>((control, _) => StartupHook.Guard(() => OnLoaded(control)));
    }

    private static void OnChanged(Control control, AvaloniaProperty property, object? value)
    {
        // Only changes made once the control is on screen: not the XAML's own values while it's being built.
        if (!control.IsLoaded)
            return;
        if (Entries.TryGetValue(Key(control, property), out var entry))
            entry.Current = value;
    }

    private static void OnLoaded(Control control)
    {
        foreach (var (owner, property) in Remembered)
        {
            if (!owner.IsInstanceOfType(control))
                continue;
            var key = Key(control, property);
            var loaded = control.GetValue(property);
            if (Entries.TryGetValue(key, out var entry) && Equals(entry.Loaded, loaded))
            {
                if (!Equals(entry.Current, loaded))
                    control.SetCurrentValue(property, entry.Current);
            }
            else
            {
                Entries[key] = new Entry { Loaded = loaded, Current = loaded };
            }
        }
    }

    /// <summary>"Window/Grid[0]/TabControl#Tabs/...:SelectedIndex": a name where there is one, else the type and its
    /// place among same-typed siblings.</summary>
    private static string Key(Control control, AvaloniaProperty property)
    {
        var parts = new List<string>();
        for (Visual? visual = control; visual is not null; visual = visual.GetVisualParent())
        {
            var type = visual.GetType().Name;
            var parent = visual.GetVisualParent();
            if (visual is StyledElement { Name: { Length: > 0 } name })
                parts.Add(type + "#" + name);
            else if (parent is null)
                parts.Add(type);
            else
            {
                var index = 0;
                foreach (var sibling in parent.GetVisualChildren())
                {
                    if (sibling == visual)
                        break;
                    if (sibling.GetType() == visual.GetType())
                        index++;
                }
                parts.Add(type + "[" + index + "]");
            }
        }
        parts.Reverse();
        return string.Join("/", parts) + ":" + property.Name;
    }
}
