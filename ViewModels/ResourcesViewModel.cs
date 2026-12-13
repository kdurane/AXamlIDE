using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.ColorValues;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Editor;
using AXamlIDE.Services.Languages;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Settings;
using AXamlIDE.Services.Xaml;
using AXamlIDE.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>What the Resources panel lists: everything, colours and brushes only, or what nothing uses.</summary>
public enum ResourceFilter { All, Colors, Icons, Unused }

/// <summary>One x:Key in the Resources panel (one row for a key the theme dictionaries define per theme).</summary>
public sealed class ResourceItem(string key, string kind, string? value, IReadOnlyList<ResourceSwatch> swatches, int uses, XamlResource first)
{
    public string Key { get; } = key;
    public string Kind { get; } = kind;
    public string? Value { get; } = value;

    /// <summary>A colour per theme it's defined in (none for things that aren't colours).</summary>
    public IReadOnlyList<ResourceSwatch> Swatches { get; } = swatches;
    public bool HasSwatches => Swatches.Count > 0;
    public int Uses { get; } = uses;
    public bool IsUnused => Uses == 0;
    public string UsesText => Uses switch { 0 => "unused", 1 => "1 use", _ => $"{Uses} uses" };
    /// <summary>A geometry resource drawn as an icon (null for anything else, or path data that doesn't parse).</summary>
    public Avalonia.Media.Geometry? Icon { get; init; }
    public bool HasIcon => Icon is not null;

    public bool IsColorOrBrush => HasSwatches || Kind.EndsWith("Brush", StringComparison.Ordinal) || Kind.EndsWith("Color", StringComparison.Ordinal);

    /// <summary>Where it's defined (the first, when there's one per theme).</summary>
    public XamlResource Definition { get; } = first;
}

/// <summary>A resource's colour in one theme, for the swatch and its tooltip ("Dark: #FF252526").</summary>
public sealed record ResourceSwatch(uint Argb, string Tip);

/// <summary>The resources one file defines, as a group in the panel.</summary>
public sealed class ResourceFileGroup(string fileName, string folder, IReadOnlyList<ResourceItem> items, bool isActiveFile)
{
    public string FileName { get; } = fileName;
    public string Folder { get; } = folder;
    public IReadOnlyList<ResourceItem> Items { get; } = items;
    public bool IsActiveFile { get; } = isActiveFile;
    public string CountText => Items.Count == 1 ? "1 resource" : $"{Items.Count} resources";
}

/// <summary>
/// The Resources panel: every x:Key the active file's project defines in AXAML (Rider's and Blend's resource
/// views), grouped by file with the active file first, with colour swatches (one per theme) and how often each is
/// used. Double-click inserts {DynamicResource Key} at the caret; F12 goes to the definition. Follows the active
/// tab, and reads again on save. Switched off in Settings &gt; Environment (Features.ResourceBrowser).
/// </summary>
public sealed partial class ResourcesViewModel : ObservableObject
{
    private readonly XamlResourceService _resources;
    private readonly DocumentManager _documents;
    private readonly NavigationService _navigator;
    private readonly IMessenger _messenger;
    private readonly IEditorSettings _settings;
    private readonly IClipboardService _clipboard;
    private XamlResourceSnapshot _snapshot = XamlResourceSnapshot.Empty;
    private string? _forPath;
    private int _generation;
    private bool _forDesign;   // showing SampleData: nothing to read

    public ResourcesViewModel(XamlResourceService resources, DocumentManager documents, NavigationService navigator,
        IMessenger messenger, IEditorSettings settings, IClipboardService clipboard)
    {
        _clipboard = clipboard;
        _resources = resources;
        _documents = documents;
        _navigator = navigator;
        _messenger = messenger;
        _settings = settings;
        documents.ActiveChanged += document =>
        {
            if (IsShown && document is not null && document.Path != _forPath)
                RefreshAsync().Forget();
        };
        documents.Saved += document =>
        {
            if (IsShown && IsSource(document.Path))
                RefreshAsync().Forget();
        };
        settings.PropertyChanged += OnSettingsChanged;
    }

    public ObservableCollection<ResourceFileGroup> Groups { get; } = [];

    [ObservableProperty]
    public partial string FilterText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAll), nameof(ShowsColors), nameof(ShowsIcons), nameof(ShowsUnused))]
    public partial ResourceFilter Filter { get; set; } = ResourceFilter.All;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InsertDynamicCommand), nameof(InsertStaticCommand), nameof(GoToDefinitionCommand), nameof(CopyKeyCommand))]
    public partial ResourceItem? SelectedItem { get; set; }

    [ObservableProperty]
    public partial string Heading { get; set; } = "";

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    public bool ShowsAll => Filter == ResourceFilter.All;
    public bool ShowsColors => Filter == ResourceFilter.Colors;
    public bool ShowsIcons => Filter == ResourceFilter.Icons;
    public bool ShowsUnused => Filter == ResourceFilter.Unused;
    public bool IsEmpty => Groups.Count == 0;

    /// <summary>What the empty panel says: open an AXAML file, or nothing matches.</summary>
    public string EmptyText => _snapshot.Resources.Count == 0
        ? "Open a file in an Avalonia project to see its resources (the x:Keys in its .axaml files)."
        : "No resources match.";

    /// <summary>The panel is on screen (set by the view), so it follows the active tab; hidden, it doesn't read anything.</summary>
    public bool IsShown
    {
        get;
        set
        {
            field = value;
            if (value && _documents.Active?.Path != _forPath)
                RefreshAsync().Forget();
        }
    }

    partial void OnFilterTextChanged(string value) => Rebuild();
    partial void OnFilterChanged(ResourceFilter value) => Rebuild();

    [RelayCommand]
    private void ShowFilter(ResourceFilter filter)
    {
        if (Filter == filter)
        {
            // A click on the chosen tab unticks its ToggleButton: tick it again.
            OnPropertyChanged(nameof(ShowsAll));
            OnPropertyChanged(nameof(ShowsColors));
            OnPropertyChanged(nameof(ShowsIcons));
            OnPropertyChanged(nameof(ShowsUnused));
            return;
        }
        Filter = filter;
    }

    /// <summary>Read the project's files again.</summary>
    [RelayCommand]
    private Task Refresh() => RefreshAsync();

    private async Task RefreshAsync()
    {
        if (!_settings.Features.ResourceBrowser || _forDesign)
            return;
        var generation = ++_generation;
        var path = _documents.Active?.Path;
        _forPath = path;
        if (path is null)
        {
            _snapshot = XamlResourceSnapshot.Empty;
            Heading = "";
            Rebuild();
            return;
        }
        IsLoading = true;
        try
        {
            var snapshot = await _resources.GetAsync(path);
            if (generation != _generation)
                return;
            _snapshot = snapshot;
            Heading = snapshot.ProjectPath is { } project ? $"Resources in {Path.GetFileNameWithoutExtension(project)}" : "";
            Rebuild();
        }
        finally
        {
            if (generation == _generation)
                IsLoading = false;
        }
    }

    /// <summary>Group and filter the last snapshot, keeping the selected key selected.</summary>
    private void Rebuild()
    {
        var selectedKey = SelectedItem?.Key;
        var filter = FilterText.Trim();
        Groups.Clear();
        var active = _forPath;
        foreach (var file in _snapshot.Resources.GroupBy(r => r.Path, StringComparer.Ordinal)
                     .OrderByDescending(g => g.Key == active)
                     .ThenBy(g => Path.GetFileName(g.Key), StringComparer.OrdinalIgnoreCase))
        {
            var items = file.GroupBy(r => r.Key, StringComparer.Ordinal)
                .Select(ToItem)
                .Where(item => Matches(item, filter))
                .OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (items.Count == 0)
                continue;
            var folder = _snapshot.ProjectPath is { } project && Path.GetDirectoryName(project) is { } root
                ? Path.GetRelativePath(root, Path.GetDirectoryName(file.Key) ?? root)
                : Path.GetDirectoryName(file.Key) ?? "";
            Groups.Add(new ResourceFileGroup(Path.GetFileName(file.Key), folder == "." ? "" : folder, items, file.Key == active));
        }
        SelectedItem = Groups.SelectMany(g => g.Items).FirstOrDefault(i => i.Key == selectedKey);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    private ResourceItem ToItem(IGrouping<string, XamlResource> definitions)
    {
        var first = definitions.First();
        var swatches = definitions
            .Where(d => d.Color is not null)
            .Select(d => new ResourceSwatch(d.Color!.Value.ToUInt32(),
                (d.Theme is { } theme ? theme + ": " : "") + Hex(d.Color!.Value)))
            .ToList();
        var value = definitions.Count() > 1 && swatches.Count > 1
            ? string.Join("  ", swatches.Select(s => s.Tip))
            : first.Value;
        _snapshot.Uses.TryGetValue(first.Key, out var uses);
        return new ResourceItem(first.Key, first.Kind, value, swatches, uses, first) { Icon = IconOf(first.PathData) };
    }

    /// <summary>The path data as a geometry to draw; null when it doesn't parse (half typed, or a binding).</summary>
    private static Avalonia.Media.Geometry? IconOf(string? pathData)
    {
        if (pathData is null)
            return null;
        try
        {
            return Avalonia.Media.Geometry.Parse(pathData);
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private bool Matches(ResourceItem item, string filter)
    {
        if (Filter == ResourceFilter.Colors && !item.IsColorOrBrush)
            return false;
        if (Filter == ResourceFilter.Icons && !item.Definition.IsGeometry)
            return false;
        if (Filter == ResourceFilter.Unused && !item.IsUnused)
            return false;
        return filter.Length == 0
               || item.Key.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || item.Kind.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || item.Value?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true;
    }

    private static string Hex(ArgbColor color) => $"#{color.ToUInt32():X8}";

    // ------------------------------------------------------------------ commands

    private bool HasSelection(ResourceItem? item) => (item ?? SelectedItem) is not null;

    /// <summary>Double-click / Enter: {DynamicResource Key} at the caret of the active AXAML file (over the selection).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void InsertDynamic(ResourceItem? item) => Insert(item ?? SelectedItem, "DynamicResource");

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void InsertStatic(ResourceItem? item) => Insert(item ?? SelectedItem, "StaticResource");

    private void Insert(ResourceItem? item, string extension)
    {
        if (item is null)
            return;
        if (_documents.Active is not { LanguageId: LanguageIds.Axaml } document)
        {
            _messenger.Send(new StatusMessage("Open an AXAML file to insert a resource into."));
            return;
        }
        var text = $"{{{extension} {item.Key}}}";
        var (start, length) = document.Selection;
        if (length <= 0)
            (start, length) = (document.CaretOffset, 0);
        start = Math.Clamp(start, 0, document.Document.TextLength);
        length = Math.Clamp(length, 0, document.Document.TextLength - start);
        document.Document.Replace(start, length, text);
        document.Reveal(start + text.Length);
        _messenger.Send(new StatusMessage($"Inserted {text}."));
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void GoToDefinition(ResourceItem? item)
    {
        if ((item ?? SelectedItem)?.Definition is not { } definition)
            return;
        var line = Math.Max(0, definition.Line - 1);
        _navigator.ToLocation(new LspLocation(new Uri(definition.Path).AbsoluteUri, new LspRange(line, 0, line, 0)));
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task CopyKey(ResourceItem? item)
        => (item ?? SelectedItem) is { } chosen ? _clipboard.SetTextAsync(chosen.Key) : Task.CompletedTask;

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IEditorSettings.Features) || _settings.Features.ResourceBrowser)
            return;
        // Switched off: let go of what was read.
        _generation++;
        _snapshot = XamlResourceSnapshot.Empty;
        _forPath = null;
        Rebuild();
    }

    private static bool IsSource(string path)
        => path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    /// <summary>For the designer (SampleData): a snapshot to show, with no project.</summary>
    internal void ShowForDesign(XamlResourceSnapshot snapshot, string activePath)
    {
        _forDesign = true;
        _snapshot = snapshot;
        _forPath = activePath;
        Heading = snapshot.ProjectPath is { } project ? $"Resources in {Path.GetFileNameWithoutExtension(project)}" : "";
        Rebuild();
        SelectedItem = Groups.FirstOrDefault()?.Items.FirstOrDefault();
    }
}
