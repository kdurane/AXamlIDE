using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AXamlIDE.PreviewHook;

/// <summary>
/// Click-to-code's half in the preview: which of the document's controls is at a point, and where a control from a
/// given line and column is. Controls are known by their XamlSourceInfo; a control from another file (inside a
/// UserControl it uses, or a template) counts as the nearest ancestor that this document made.
/// Answers are one line of text: "el line column x y width height", "root x y width height", "none", or "nosource"
/// when the preview has no source information at all (an older Avalonia, or a Release build).
/// </summary>
internal static class PreviewElements
{
    private static Window? _window;      // the preview's current window: the host makes a new one for every update
    private static string? _documentUri; // the XAML it was loaded from, as XamlSourceInfo names it

    /// <summary>The UI thread's dispatcher, taken on that thread once a window has loaded; null before.</summary>
    public static Dispatcher? Dispatcher { get; private set; }

    public static void Register()
        => Control.LoadedEvent.AddClassHandler<Window>((window, _) => StartupHook.Guard(() =>
        {
            Dispatcher = Dispatcher.UIThread;   // we're on the UI thread here, so this is safe
            _window = window;
            _documentUri = null;
        }));

    /// <summary>"hit x y" or "find line:column|root ...". Runs on the UI thread.</summary>
    public static string Answer(string[] request)
    {
        if (_window is not { IsVisible: true } window)
            return "none";
        var uri = _documentUri ??= DocumentUri(window);
        if (uri is null)
            return "nosource";
        switch (request)
        {
            case ["hit", var x, var y]:
                return At(window, uri, new Point(Number(x), Number(y))) is { } hit
                    ? Element(window, hit, SourceInfo.Of(hit)!.Value)
                    : Root(window);
            case ["find", .. var positions]:
                foreach (var position in positions)
                {
                    if (position == "root")
                        return Root(window);
                    if (position.Split(':') is [var line, var column]
                        && Find(window, uri, int.Parse(line, CultureInfo.InvariantCulture), int.Parse(column, CultureInfo.InvariantCulture)) is { } found)
                        return Element(window, found, SourceInfo.Of(found)!.Value);
                }
                return "none";
            default:
                return "none";
        }
    }

    /// <summary>The source of the first control made from XAML below the window: the document's root content.</summary>
    private static string? DocumentUri(Window window)
    {
        var queue = new Queue<ILogical>();
        queue.Enqueue(window);
        while (queue.Count > 0)
        {
            var item = queue.Dequeue();
            if (item != window && SourceInfo.Of(item) is { } info)
                return info.Uri;
            foreach (var child in item.GetLogicalChildren())
                queue.Enqueue(child);
        }
        return null;
    }

    /// <summary>
    /// The innermost control this document made at the point, topmost first (later and higher-ZIndex children win).
    /// Visuals that aren't the document's, and have none of its controls below them at the point, are looked through:
    /// the overlay and adorner layers Avalonia adds over the whole window once something has had focus, a template's
    /// parts (they count as the control they belong to).
    /// </summary>
    private static Visual? At(Window window, string uri, Point point)
    {
        Visual? Search(Visual visual)
        {
            if (!visual.IsVisible)
                return null;
            var contains = BoundsIn(window, visual).Contains(point);
            if (!contains && visual.ClipToBounds)
                return null;
            foreach (var child in visual.GetVisualChildren().Select((child, index) => (child, index))
                         .OrderByDescending(c => c.child.ZIndex).ThenByDescending(c => c.index).Select(c => c.child))
                if (Search(child) is { } hit)
                    return hit;
            return contains && visual != window && SourceInfo.Of(visual) is { } info && info.Uri == uri ? visual : null;
        }
        return Search(window);
    }

    private static Visual? Find(Window window, string uri, int line, int column)
    {
        var stack = new Stack<Visual>();
        stack.Push(window);
        while (stack.Count > 0)
        {
            var visual = stack.Pop();
            if (!visual.IsVisible)
                continue;
            if (SourceInfo.Of(visual) is { } info && info.Line == line && info.Column == column && info.Uri == uri)
                return visual;
            foreach (var child in visual.GetVisualChildren().Reverse())
                stack.Push(child);
        }
        return null;
    }

    private static string Element(Window window, Visual visual, SourceInfo info)
        => FormattableString.Invariant($"el {info.Line} {info.Column} {Format(BoundsIn(window, visual))}");

    /// <summary>The document's root element (it has no source information of its own): the window's content.</summary>
    private static string Root(Window window)
        => "root " + Format(BoundsIn(window, window.Content as Visual ?? window));

    private static Rect BoundsIn(Window window, Visual visual)
        => visual.TransformToVisual(window) is { } transform ? new Rect(visual.Bounds.Size).TransformToAABB(transform) : default;

    private static string Format(Rect r) => FormattableString.Invariant($"{r.X:0.##} {r.Y:0.##} {r.Width:0.##} {r.Height:0.##}");

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
}
