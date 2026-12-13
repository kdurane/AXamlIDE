using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using AXamlIDE.Messages;
using AXamlIDE.Services.Editor;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Preview;
using AXamlIDE.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>A control in the running app, as the Live Visual Tree lists it.</summary>
public sealed partial class LiveTreeNode(int id, string type, string? name, string? classes, string? file, int line, int column, bool isHidden)
    : ObservableObject
{
    public int Id { get; } = id;
    public string Type { get; } = type;
    public string? Name { get; } = name;
    public string? Classes { get; } = classes;

    /// <summary>The XAML file it was written in (a path or avares:// URI as Avalonia gives it), null for template parts and code.</summary>
    public string? File { get; } = file;
    public int Line { get; } = line;
    public int Column { get; } = column;
    public bool IsHidden { get; } = isHidden;
    public LiveTreeNode? Parent { get; set; }
    public ObservableCollection<LiveTreeNode> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    public string NameText => Name is null ? "" : "#" + Name;
    public string ClassesText => Classes is null ? "" : "." + Classes.Replace(" ", " .");

    /// <summary>"MainView.axaml:12" for controls written in XAML.</summary>
    public string SourceText => File is null ? "" : $"{System.IO.Path.GetFileName(File.Replace('\\', '/'))}:{Line}";
}

/// <summary>One property of the selected control: name, value, and where the value comes from.</summary>
public sealed record LiveProperty(string Name, string? Value, string? Source, string? AttachedOwner)
{
    public string DisplayName => AttachedOwner is null ? Name : $"{AttachedOwner}.{Name}";
    public bool IsSet => Source is not null;
}

/// <summary>
/// The Live Visual Tree panel (Visual Studio's Live Visual Tree and Live Property Explorer, Avalonia's DevTools): the
/// controls of the Avalonia app the IDE is running or debugging, as a tree, with the selected one's properties beside
/// it. Selecting a control outlines it in the app; Pick in App outlines what's under the pointer there and selects
/// what's clicked; Go to XAML opens where it was written (Debug builds of Avalonia 11.3 and later know). The app
/// talks to us through the hook <see cref="LiveTreeService"/> loads into it. The tree is read again every few
/// seconds while the panel shows, keeping what's open and selected. Off with Features.LiveVisualTree.
/// </summary>
public sealed partial class LiveTreeViewModel : ObservableObject
{
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PickPollEvery = TimeSpan.FromMilliseconds(250);

    private readonly LiveTreeService _live;
    private readonly NavigationService _navigator;
    private readonly IMessenger _messenger;
    private readonly DispatcherTimer _refresh;
    private readonly DispatcherTimer _pickPoll;
    private readonly Dictionary<int, LiveTreeNode> _byId = [];
    private bool _reading;
    private bool _forDesign;
    private int _propsGeneration;

    public LiveTreeViewModel(LiveTreeService live, NavigationService navigator, IMessenger messenger)
    {
        _live = live;
        _navigator = navigator;
        _messenger = messenger;
        _refresh = new DispatcherTimer { Interval = RefreshEvery };
        _refresh.Tick += (_, _) => RefreshAsync().Forget();
        _pickPoll = new DispatcherTimer { Interval = PickPollEvery };
        _pickPoll.Tick += (_, _) => PollPickAsync().Forget();
        live.SessionChanged += () => Dispatcher.UIThread.Post(OnSessionChanged);
    }

    public ObservableCollection<LiveTreeNode> Roots { get; } = [];
    public ObservableCollection<LiveProperty> Properties { get; } = [];
    private List<LiveProperty> _allProperties = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoToXamlCommand))]
    public partial LiveTreeNode? SelectedNode { get; set; }

    /// <summary>Visual tree (template parts too) rather than the logical tree (VS's "Just My XAML" off).</summary>
    [ObservableProperty]
    public partial bool ShowTemplateParts { get; set; }

    /// <summary>List every property, not just the ones something has set.</summary>
    [ObservableProperty]
    public partial bool ShowDefaultValues { get; set; }

    [ObservableProperty]
    public partial string PropertyFilter { get; set; } = "";

    [ObservableProperty]
    public partial bool IsPicking { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    /// <summary>"Button: Avalonia.Controls.Button  ·  DataContext: MainViewModel", above the properties.</summary>
    [ObservableProperty]
    public partial string SelectedHeading { get; set; } = "";

    public bool IsRunning => _live.IsRunning || _forDesign;
    public bool IsEmpty => Roots.Count == 0;

    /// <summary>What the panel says when there's nothing to show.</summary>
    public string EmptyText => _live.IsRunning
        ? "Waiting for the app's window..."
        : "Run or debug an Avalonia app (F5 or Ctrl+F5) to see its controls here. The IDE adds a small hook to apps it starts (Settings > Environment > Live Visual Tree).";

    /// <summary>The panel is on screen (set by the view): only then is the app asked anything.</summary>
    public bool IsShown
    {
        get;
        set
        {
            field = value;
            if (value && IsRunning)
            {
                RefreshAsync().Forget();
                _refresh.Start();
            }
            else
            {
                _refresh.Stop();
                if (!value)
                    _live.RequestAsync("highlight none").Forget();
            }
        }
    }

    partial void OnShowTemplatePartsChanged(bool value) => RefreshAsync().Forget();
    partial void OnShowDefaultValuesChanged(bool value) => FilterProperties();
    partial void OnPropertyFilterChanged(string value) => FilterProperties();

    partial void OnSelectedNodeChanged(LiveTreeNode? value)
    {
        if (_forDesign)
            return;
        _live.RequestAsync(value is null ? "highlight none" : $"highlight {value.Id}").Forget();
        LoadPropertiesAsync(value).Forget();
    }

    private void OnSessionChanged()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(EmptyText));
        if (!_live.IsRunning)
        {
            IsPicking = false;
            _pickPoll.Stop();
            _refresh.Stop();
            Roots.Clear();
            _byId.Clear();
            Properties.Clear();
            SelectedHeading = "";
            Status = "";
            OnPropertyChanged(nameof(IsEmpty));
            return;
        }
        if (IsShown)
        {
            _refresh.Start();
            RefreshAsync().Forget();
        }
    }

    // ------------------------------------------------------------------ the tree

    [RelayCommand]
    private Task Refresh() => RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_reading || !_live.IsRunning)
            return;
        _reading = true;
        try
        {
            var answer = await _live.RequestAsync(ShowTemplateParts ? "tree visual" : "tree logical");
            if (answer is null or "none" || !answer.StartsWith('{'))
                return;   // not connected yet, or no window
            Apply(answer);
        }
        catch (JsonException ex)
        {
            Status = $"Couldn't read the app's tree: {ex.Message}";
        }
        finally
        {
            _reading = false;
        }
    }

    /// <summary>Show a tree read from the app, keeping open what was open and the selection.</summary>
    private void Apply(string json)
    {
        using var document = JsonDocument.Parse(json);
        var files = document.RootElement.GetProperty("files").EnumerateArray().Select(f => f.GetString() ?? "").ToArray();
        var expanded = _byId.Values.Where(n => n.IsExpanded).Select(n => n.Id).ToHashSet();
        var firstTime = _byId.Count == 0;
        var selected = SelectedNode?.Id;
        _byId.Clear();

        LiveTreeNode Read(JsonElement element, LiveTreeNode? parent, int depth)
        {
            var id = element.GetProperty("i").GetInt32();
            var file = element.TryGetProperty("f", out var f) && f.GetInt32() is var index && index < files.Length ? files[index] : null;
            var node = new LiveTreeNode(id, element.GetProperty("t").GetString() ?? "",
                element.TryGetProperty("n", out var n) ? n.GetString() : null,
                element.TryGetProperty("c", out var c) ? c.GetString() : null,
                file,
                element.TryGetProperty("l", out var l) ? l.GetInt32() : 0,
                element.TryGetProperty("o", out var o) ? o.GetInt32() : 0,
                element.TryGetProperty("h", out _))
            {
                Parent = parent,
                IsExpanded = expanded.Contains(id) || (firstTime && depth < 3)
            };
            _byId[id] = node;
            if (element.TryGetProperty("k", out var children))
                foreach (var child in children.EnumerateArray())
                    node.Children.Add(Read(child, node, depth + 1));
            return node;
        }

        var roots = document.RootElement.GetProperty("roots").EnumerateArray().Select(r => Read(r, null, 0)).ToList();
        Roots.Clear();
        foreach (var root in roots)
            Roots.Add(root);
        OnPropertyChanged(nameof(IsEmpty));
        Status = $"{_byId.Count} controls";

        // The same control again: its properties are read again too (live values).
        if (selected is { } id)
            SelectedNode = _byId.GetValueOrDefault(id);
    }

    /// <summary>Open the tree down to a node and select it (after a pick in the app).</summary>
    private void Reveal(LiveTreeNode node)
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
            parent.IsExpanded = true;
        SelectedNode = node;
    }

    // ------------------------------------------------------------------ properties

    private async Task LoadPropertiesAsync(LiveTreeNode? node)
    {
        var generation = ++_propsGeneration;
        if (node is null)
        {
            _allProperties = [];
            SelectedHeading = "";
            FilterProperties();
            return;
        }
        var answer = await _live.RequestAsync($"props {node.Id}");
        if (generation != _propsGeneration || answer is null || !answer.StartsWith('{'))
            return;
        try
        {
            using var document = JsonDocument.Parse(answer);
            var root = document.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : node.Type;
            var dataContext = root.TryGetProperty("dataContext", out var d) ? d.GetString() : null;
            SelectedHeading = dataContext is null ? type ?? "" : $"{type}   ·   DataContext: {dataContext}";
            _allProperties = [.. root.GetProperty("props").EnumerateArray().Select(p => new LiveProperty(
                p.GetProperty("n").GetString() ?? "",
                p.TryGetProperty("v", out var v) ? v.GetString() : null,
                p.TryGetProperty("p", out var s) ? s.GetString() : null,
                p.TryGetProperty("a", out var a) ? a.GetString() : null))];
            FilterProperties();
        }
        catch (JsonException ex)
        {
            Status = $"Couldn't read the properties: {ex.Message}";
        }
    }

    private void FilterProperties()
    {
        var filter = PropertyFilter.Trim();
        Properties.Clear();
        foreach (var property in _allProperties)
            if ((ShowDefaultValues || property.IsSet || filter.Length > 0)
                && (filter.Length == 0 || property.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    || property.Value?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true))
                Properties.Add(property);
    }

    // ------------------------------------------------------------------ picking and going to the XAML

    /// <summary>Pick in App: the control under the pointer in the app is outlined; clicking it selects it here.</summary>
    [RelayCommand]
    private async Task TogglePick()
    {
        if (!_live.IsRunning)
            return;
        var on = !IsPicking;
        if (await _live.RequestAsync(on ? "pick on" : "pick off") is null)
        {
            IsPicking = false;
            Status = "The app isn't connected yet.";
            return;
        }
        IsPicking = on;
        if (on)
        {
            _pickPoll.Start();
            Status = "Click a control in the app to select it here.";
        }
        else
            _pickPoll.Stop();
    }

    private async Task PollPickAsync()
    {
        if (!IsPicking)
        {
            _pickPoll.Stop();
            return;
        }
        if (await _live.RequestAsync("picked") is not { } answer || !int.TryParse(answer, out var id))
            return;
        IsPicking = false;
        _pickPoll.Stop();
        if (!_byId.ContainsKey(id))
            await RefreshAsync();
        if (_byId.TryGetValue(id, out var node))
        {
            Reveal(node);
            Status = $"Picked {node.Type}{(node.Name is null ? "" : " #" + node.Name)}.";
        }
    }

    private bool CanGoToXaml(LiveTreeNode? node) => (node ?? SelectedNode) is not null;

    /// <summary>
    /// Open the XAML the control was written in, at its tag: for a template part (no source of its own), the
    /// nearest control above it that has one.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanGoToXaml))]
    private void GoToXaml(LiveTreeNode? node)
    {
        var withSource = node ?? SelectedNode;
        while (withSource is { File: null })
            withSource = withSource.Parent;
        if (withSource is null)
        {
            _messenger.Send(new StatusMessage("This control has no XAML source: it's made in code, or the app is a Release build (or Avalonia before 11.3)."));
            return;
        }
        if (LiveTreeSources.ToPath(withSource.File!, _live.ProjectPath) is not { } path)
        {
            _messenger.Send(new StatusMessage($"Couldn't find {withSource.File} in the workspace."));
            return;
        }
        var line = Math.Max(0, withSource.Line - 1);
        var column = Math.Max(0, withSource.Column - 1);
        _navigator.ToLocation(new LspLocation(new Uri(path).AbsoluteUri, new LspRange(line, column, line, column)));
    }

    /// <summary>For the designer (SampleData): a tree and properties to show, no app.</summary>
    internal void ShowForDesign(string treeJson, int selectedId, IEnumerable<LiveProperty> properties, string heading)
    {
        _forDesign = true;
        Apply(treeJson);
        if (_byId.TryGetValue(selectedId, out var node))
            Reveal(node);
        _allProperties = [.. properties];
        SelectedHeading = heading;
        FilterProperties();
        OnPropertyChanged(nameof(IsRunning));
    }
}

/// <summary>Where a control's XAML is on disk, from the URI Avalonia's XamlSourceInfo gives.</summary>
public static class LiveTreeSources
{
    /// <summary>
    /// A file:// URI or a plain path as it is; avares://Assembly/Folder/View.axaml under the running project's folder
    /// (or the folder of the project with that assembly name, beside it). Null when it isn't there.
    /// </summary>
    public static string? ToPath(string source, string? projectPath)
    {
        const string avares = "avares://";
        if (source.StartsWith(avares, StringComparison.OrdinalIgnoreCase))
        {
            // Not through Uri: it lower-cases the assembly name.
            var rest = source[avares.Length..];
            var slash = rest.IndexOf('/');
            if (slash < 0 || projectPath is null || Path.GetDirectoryName(projectPath) is not { } folder)
                return null;
            var assembly = rest[..slash];
            var relative = Uri.UnescapeDataString(rest[(slash + 1)..]).Replace('/', Path.DirectorySeparatorChar);
            var here = Path.Combine(folder, relative);
            if (File.Exists(here))
                return here;
            // Another project of the solution: a sibling folder named after the assembly.
            var sibling = Path.Combine(Path.GetDirectoryName(folder) ?? folder, assembly, relative);
            return File.Exists(sibling) ? sibling : null;
        }
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.IsFile)
            return File.Exists(uri.LocalPath) ? uri.LocalPath : null;
        return Path.IsPathRooted(source) && File.Exists(source) ? source : null;
    }
}
