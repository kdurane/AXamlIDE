using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Diagnostics;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AXamlIDE.PreviewHook;

/// <summary>
/// The Live Visual Tree's half inside an app the IDE runs (like Avalonia's DevTools):
/// the app's windows and their controls, a control's properties, an outline over the control picked in the IDE, and
/// picking a control by clicking it in the app. Answers are one line of JSON (or "none"):
///   "tree visual|logical"  → {"files":[uri...],"roots":[node...]}; a node is {"i":id,"t":type,"n":name,"c":classes,
///                            "f":file index,"l":line,"o":column,"k":[children]} (empty ones left out);
///   "props id"             → {"type":..,"dataContext":..,"f":..,"l":..,"o":..,"props":[{"n","v","p","a"}]};
///   "highlight id|none"    → "ok";
///   "pick on|off"          → "ok": while on, the control under the pointer is outlined, and a click picks it
///                            (the click goes no further);
///   "picked"               → the picked control's id, once ("none" until there is one);
///   "reload path xaml [before]" → XAML hot reload (see <see cref="HotReload"/>);
///   "csharp updates"       → C# hot reload (see <see cref="CodeReload"/>).
/// Controls are known by an id given the first time they're listed; the IDE refers to them by it.
/// </summary>
internal static class LiveTree
{
    public const string ChannelVariable = "AXAMLIDE_LIVE_CHANNEL";
    private const int MaxNodes = 20000;

    private static readonly ConditionalWeakTable<object, StrongBox<int>> Ids = [];
    private static readonly Dictionary<int, WeakReference<Visual>> ById = [];
    private static readonly List<WeakReference<TopLevel>> TopLevels = [];
    private static int _nextId;
    private static Control? _outline;
    private static bool _picking;
    private static int? _picked;

    /// <summary>The UI thread's dispatcher, taken on that thread once a window has loaded; null before.</summary>
    public static Dispatcher? Dispatcher { get; private set; }

    public static void Register()
        => Control.LoadedEvent.AddClassHandler<TopLevel>((topLevel, _) => StartupHook.Guard(() =>
        {
            Dispatcher = Dispatcher.UIThread;   // on the UI thread here, so this is safe
            TopLevels.RemoveAll(w => !w.TryGetTarget(out TopLevel? _));
            if (!TopLevels.Exists(w => w.TryGetTarget(out var known) && known == topLevel))
            {
                TopLevels.Add(new WeakReference<TopLevel>(topLevel));
                topLevel.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
                topLevel.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            }
        }));

    /// <summary>Runs on the UI thread.</summary>
    public static string Answer(string[] request)
    {
        switch (request)
        {
            case ["tree", var kind]:
                return Tree(kind == "logical");
            case ["props", var id]:
                return Find(id) is { } visual ? Properties(visual) : "none";
            case ["highlight", var id]:
                Outline(Find(id));
                return "ok";
            case ["pick", var onOff]:
                _picking = onOff == "on";
                if (!_picking)
                    Outline(null);
                return "ok";
            case ["reload", var path, var xaml]:
                return HotReload.Reload(path, xaml, null, LiveTopLevels());
            case ["reload", var path, var xaml, var before]:
                return HotReload.Reload(path, xaml, before, LiveTopLevels());
            case ["csharp", var updates]:
                return CodeReload.Apply(updates);
            case ["picked"]:
                var picked = _picked;
                _picked = null;
                return picked is { } p ? p.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none";
            default:
                return "none";
        }
    }

    private static IEnumerable<TopLevel> LiveTopLevels()
    {
        foreach (var weak in TopLevels)
            if (weak.TryGetTarget(out var topLevel))
                yield return topLevel;
    }

    // ------------------------------------------------------------------ the tree

#pragma warning disable IDE1006 // one-letter JSON names: the tree goes over the wire on every refresh
    private sealed class Node
    {
        public int i { get; set; }
        public string t { get; set; } = "";
        public string? n { get; set; }
        public string? c { get; set; }
        public int? f { get; set; }
        public int? l { get; set; }
        public int? o { get; set; }
        public bool? h { get; set; }   // hidden (IsVisible false)
        public List<Node>? k { get; set; }
    }
#pragma warning restore IDE1006

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    private static string Tree(bool logical)
    {
        var files = new List<string>();
        var fileIndex = new Dictionary<string, int>();
        var count = 0;

        Node Build(Visual visual)
        {
            count++;
            var node = new Node { i = IdOf(visual), t = visual.GetType().Name };
            if (visual is StyledElement styled)
            {
                if (!string.IsNullOrEmpty(styled.Name))
                    node.n = styled.Name;
                if (styled.Classes.Count > 0)
                    node.c = string.Join(" ", styled.Classes.Where(c => !c.StartsWith(':')));
                if (node.c?.Length == 0)
                    node.c = null;
            }
            if (!visual.IsVisible)
                node.h = true;
            if (SourceInfo.Of(visual) is { } info)
            {
                if (!fileIndex.TryGetValue(info.Uri, out var index))
                {
                    fileIndex[info.Uri] = index = files.Count;
                    files.Add(info.Uri);
                }
                (node.f, node.l, node.o) = (index, info.Line, info.Column);
            }
            var children = logical
                ? (visual as ILogical)?.GetLogicalChildren().OfType<Visual>() ?? []
                : visual.GetVisualChildren();
            foreach (var child in children)
            {
                if (count >= MaxNodes)
                    break;
                if (child == _outline)
                    continue;
                (node.k ??= []).Add(Build(child));
            }
            return node;
        }

        var roots = new List<Node>();
        foreach (var weak in TopLevels)
            if (weak.TryGetTarget(out var topLevel) && topLevel.IsVisible)
                roots.Add(Build(topLevel));
        return JsonSerializer.Serialize(new { files, roots }, Json);
    }

    // ------------------------------------------------------------------ properties

#pragma warning disable IDE1006 // one-letter JSON names: the tree goes over the wire on every refresh
    private sealed class Property
    {
        public string n { get; set; } = "";
        public string? v { get; set; }
        public string? p { get; set; }   // where the value comes from: LocalValue, Style, Template... (null: default)
        public string? a { get; set; }   // an attached property's owner
    }
#pragma warning restore IDE1006

    private static string Properties(Visual visual)
    {
        var props = new List<Property>();
        if (visual is AvaloniaObject target)
        {
            var registry = AvaloniaPropertyRegistry.Instance;
            foreach (var property in registry.GetRegistered(target))
                props.Add(Describe(target, property, attachedOwner: null));
            foreach (var type in Ancestry(visual.GetType()).Concat([typeof(Grid), typeof(Canvas), typeof(DockPanel), typeof(ToolTip), typeof(ScrollViewer)]).Distinct())
                foreach (var property in registry.GetRegisteredAttached(type))
                    if (target.IsSet(property))
                        props.Add(Describe(target, property, property.OwnerType.Name));
        }
        var info = SourceInfo.Of(visual);
        var dataContext = (visual as StyledElement)?.DataContext;
        return JsonSerializer.Serialize(new
        {
            type = visual.GetType().FullName,
            dataContext = dataContext?.GetType().FullName,
            file = info?.Uri,
            line = info?.Line,
            column = info?.Column,
            props = props.DistinctBy(p => (p.a, p.n)).OrderBy(p => p.p is null).ThenBy(p => p.n, StringComparer.Ordinal).ToList()
        }, Json);
    }

    private static IEnumerable<Type> Ancestry(Type type)
    {
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
            yield return current;
    }

    private static Property Describe(AvaloniaObject target, AvaloniaProperty property, string? attachedOwner)
    {
        string? priority = null;
        object? value;
        try
        {
            var diagnostic = target.GetDiagnostic(property);
            value = diagnostic.Value;
            if (diagnostic.Priority != Avalonia.Data.BindingPriority.Unset)
                priority = diagnostic.Priority.ToString();
        }
        catch (Exception)
        {
            value = target.GetValue(property);
        }
        return new Property { n = property.Name, v = Text(value), p = priority, a = attachedOwner };
    }

    private static string? Text(object? value)
    {
        var text = value switch
        {
            null => null,
            string s => s,
            IBrush brush when brush is ISolidColorBrush solid => solid.Color.ToString(),
            _ => value.ToString()
        };
        return text is { Length: > 300 } ? text[..300] + "…" : text;
    }

    // ------------------------------------------------------------------ outline and picking

    private static void Outline(Visual? visual)
    {
        if (_outline?.Parent is Panel oldLayer)
            oldLayer.Children.Remove(_outline);
        _outline = null;
        if (visual is null || AdornerLayer.GetAdornerLayer(visual) is not { } layer)
            return;
        var outline = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x1E, 0x90, 0xFF)),
            BorderThickness = new Thickness(2),
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0x1E, 0x90, 0xFF)),
            IsHitTestVisible = false
        };
        AdornerLayer.SetAdornedElement(outline, visual);
        layer.Children.Add(outline);
        _outline = outline;
    }

    private static void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_picking || sender is not TopLevel topLevel)
            return;
        StartupHook.Guard(() => Outline(ControlAt(topLevel, e.GetPosition(topLevel))));
    }

    private static void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_picking || sender is not TopLevel topLevel)
            return;
        StartupHook.Guard(() =>
        {
            if (ControlAt(topLevel, e.GetPosition(topLevel)) is { } picked)
                _picked = IdOf(picked);
            _picking = false;
            Outline(null);
            e.Handled = true;   // the pick isn't a click on the app's control
        });
    }

    private static Visual? ControlAt(TopLevel topLevel, Point point)
        => topLevel.InputHitTest(point) as Visual;

    // ------------------------------------------------------------------ ids

    private static int IdOf(Visual visual)
    {
        if (Ids.TryGetValue(visual, out var known))
            return known.Value;
        var id = ++_nextId;
        Ids.Add(visual, new StrongBox<int>(id));
        ById[id] = new WeakReference<Visual>(visual);
        if (ById.Count > MaxNodes * 4)
            foreach (var gone in ById.Where(pair => !pair.Value.TryGetTarget(out _)).Select(pair => pair.Key).ToList())
                ById.Remove(gone);
        return id;
    }

    private static Visual? Find(string id)
        => int.TryParse(id, out var number) && ById.TryGetValue(number, out var weak) && weak.TryGetTarget(out var visual) ? visual : null;
}
