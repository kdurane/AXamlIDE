using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Languages;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Navigation;
using AXamlIDE.Services.Settings;
using AXamlIDE.Services.Workspace;
using AXamlIDE.Services.Xaml;
using AXamlIDE.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>One part of the breadcrumb path, with the entries beside it (its drop-down).</summary>
public sealed record BreadcrumbItem(OutlineNode Node, IReadOnlyList<OutlineNode> Neighbours, bool IsFirst);

/// <summary>
/// The navigation bar above the editor (Views/NavigationBarView), for the selected tab: Project | Type | Member
/// drop-downs, or the breadcrumb path to the caret (Settings > Navigation). C# outlines come from the language server
/// 300 ms after typing stops or the tab changes; AXAML outlines from <see cref="XamlElementTree"/>. Each file's last
/// outline is kept with the text version it was made from, so going back to an unchanged tab shows it at once.
/// The selected tab's DocumentView passes the caret in (<see cref="CaretOffset"/>), and what's selected follows it.
/// </summary>
public sealed partial class OutlineViewModel : ObservableObject, IDisposable
{
    private readonly DocumentManager _documents;
    private readonly IMessenger _messenger;
    private readonly LanguageSessionService _languages;
    private readonly WorkspaceModel _workspace;
    private readonly SettingsViewModel _settings;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    private OpenDocument? _document;          // the active document whose text we are watching
    private CancellationTokenSource? _requestCts;
    private int _requestSequence;
    private IReadOnlyList<OutlineNode> _roots = [];

    private sealed record CachedOutline(ITextSourceVersion? Version, IReadOnlyList<OutlineNode> Roots);
    private readonly ConditionalWeakTable<OpenDocument, CachedOutline> _cache = [];

    public OutlineViewModel(DocumentManager documents, LanguageSessionService languages, IMessenger messenger,
        WorkspaceModel workspace, SettingsViewModel settings)
    {
        _documents = documents;
        _messenger = messenger;
        _languages = languages;
        _workspace = workspace;
        _settings = settings;

        _timer.Tick += OnTimer;
        _documents.ActiveChanged += OnActiveDocumentChanged;
        settings.PropertyChanged += OnSettingsChanged;
        languages.ClientAttached += document =>
        {
            if (ReferenceEquals(document, _documents.Active))
                Dispatcher.UIThread.Post(QueueUpdate);
        };
    }

    /// <summary>The bar's style from Settings (drop-downs, breadcrumbs, or none).</summary>
    public NavigationBarStyle Style => _settings.Features.NavigationBar;

    /// <summary>C# types and members listed A–Z (Settings), or in file order. AXAML elements always keep theirs.</summary>
    public bool SortByName => _settings.Features.SortNavigationBarByName;

    /// <summary>The A–Z button at the top of the drop-downs: flips <see cref="SortByName"/>.</summary>
    public System.Windows.Input.ICommand ToggleSortCommand => _settings.ToggleNavigationBarSortCommand;

    public bool ShowDropDowns => Style == NavigationBarStyle.DropDowns && HasOutline;
    public bool ShowBreadcrumbs => Style == NavigationBarStyle.Breadcrumbs && HasOutline;

    /// <summary>C# and AXAML files have an outline; others get no bar.</summary>
    public bool HasOutline => IsCSharp || IsXaml;
    public bool IsCSharp => _document?.LanguageId == LanguageIds.CSharp;
    public bool IsXaml => _document is { } document && FileKinds.IsAxaml(document.Path);

    /// <summary>The file's project ("Miscellaneous Files" outside one).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Projects))]
    public partial string ProjectName { get; private set; } = "";

    /// <summary>The left drop-down's list: the file's project.</summary>
    public IReadOnlyList<string> Projects => ProjectName.Length == 0 ? [] : [ProjectName];

    /// <summary>The middle drop-down: the file's types (C#), or every element, indented (AXAML).</summary>
    public ObservableCollection<OutlineNode> Types { get; } = [];
    [ObservableProperty] public partial OutlineNode? SelectedType { get; set; }

    /// <summary>The right drop-down (C#): the selected type's members.</summary>
    public ObservableCollection<OutlineNode> Members { get; } = [];
    [ObservableProperty] public partial OutlineNode? SelectedMember { get; set; }

    public ObservableCollection<BreadcrumbItem> Breadcrumbs { get; } = [];

    /// <summary>What an empty drop-down says: "Loading…" until the outline arrives, or that the file has none.</summary>
    [ObservableProperty] public partial string? Placeholder { get; private set; }

    /// <summary>The caret in the selected tab (set by its DocumentView): what's selected follows it.</summary>
    public int CaretOffset
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            ShowCaret();
        }
    }

    /// <summary>Go to an entry: picked in a drop-down or a breadcrumb's list.</summary>
    [RelayCommand]
    public void NavigateTo(OutlineNode? node)
    {
        // Its range is just the name: picking the class the caret is already inside still goes to the class's name.
        if (node is not null)
            _messenger.Send(new NavigateToOutlineItemMessage(
                new DocumentOutlineItem(node.Name, node.Kind, node.NavigationOffset, node.NavigationOffset, node.NavigationOffset)));
    }

    // ------------------------------------------------------------ triggers

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IEditorSettings.Features))
            return;
        var sortChanged = _shownSortByName != SortByName;
        RaiseShape();
        if (sortChanged && _roots.Count > 0)
        {
            Breadcrumbs.Clear();   // same path, but its lists change order
            Show(_roots);
        }
    }

    private bool _shownSortByName;

    private void RaiseShape()
    {
        OnPropertyChanged(nameof(Style));
        OnPropertyChanged(nameof(SortByName));
        OnPropertyChanged(nameof(HasOutline));
        OnPropertyChanged(nameof(IsCSharp));
        OnPropertyChanged(nameof(IsXaml));
        OnPropertyChanged(nameof(ShowDropDowns));
        OnPropertyChanged(nameof(ShowBreadcrumbs));
    }

    private void OnActiveDocumentChanged(OpenDocument? document)
    {
        _document?.Document.Changed -= OnTextChanged;
        _document = document;
        _document?.Document.Changed += OnTextChanged;

        Clear();
        RaiseShape();
        ProjectName = document is null ? "" : ProjectOf(document.Path);
        if (document is null || !HasOutline)
        {
            _timer.Stop();
            return;
        }
        if (_cache.TryGetValue(document, out var cached) && cached.Version is not null
            && ReferenceEquals(cached.Version, document.Document.Version))
        {
            _timer.Stop();   // a fetch queued for the previous tab
            Show(cached.Roots);   // unchanged since it was fetched
            return;
        }
        QueueUpdate();
    }

    private string ProjectOf(string path)
    {
        try
        {
            if (_workspace.FindProjectForDocument(path) is { } project)
                return Path.GetFileNameWithoutExtension(project);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // its folder is gone or can't be read
        }
        return "Miscellaneous Files";
    }

    private void OnTextChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (HasOutline)
            QueueUpdate();
    }

    private void QueueUpdate()
    {
        if (_roots.Count == 0)
            Placeholder = "Loading…";
        _timer.Stop();
        _timer.Start();
    }

    private void OnTimer(object? sender, EventArgs e)
    {
        _timer.Stop();
        if (_documents.Active is not { } document)
            Clear();
        else if (IsXaml)
            ShowXaml(document);
        else
            UpdateAsync(document).Forget();
    }

    // ------------------------------------------------------------ fetching

    private void ShowXaml(OpenDocument document)
    {
        var roots = OutlineTree.FromXaml(XamlElementTree.Parse(document.Document.Text));
        _cache.AddOrUpdate(document, new CachedOutline(document.Document.Version, roots));
        Show(roots);
    }

    private async Task UpdateAsync(OpenDocument document)
    {
        var requestSequence = Interlocked.Increment(ref _requestSequence);
        _requestCts?.Cancel();
        _requestCts?.Dispose();
        _requestCts = null;

        if (!ReferenceEquals(_documents.Active, document)
            || document.LanguageId != LanguageIds.CSharp
            || _languages.ClientFor(document) is not { } client)
        {
            Clear();
            return;
        }

        var version = document.Document.Version;   // the text the outline is made from
        var cancellation = new CancellationTokenSource();
        _requestCts = cancellation;
        try
        {
            var symbols = await client.DocumentSymbolsAsync(document.Uri, cancellation.Token);
            if (cancellation.IsCancellationRequested
                || requestSequence != Volatile.Read(ref _requestSequence)
                || !ReferenceEquals(_documents.Active, document))
                return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (requestSequence != Volatile.Read(ref _requestSequence)
                    || !ReferenceEquals(_documents.Active, document))
                    return;

                var roots = OutlineTree.Build(symbols
                    .Where(symbol => IsOutlineKind(symbol.Kind))
                    .Select(symbol =>
                    {
                        var start = document.OffsetOf(symbol.Range.StartLine, symbol.Range.StartChar);
                        var end = document.OffsetOf(symbol.Range.EndLine, symbol.Range.EndChar);
                        return new OutlineNode
                        {
                            Name = WithoutType(symbol.Name),
                            Kind = symbol.Kind,
                            Start = start,
                            End = Math.Max(start, end),
                            NavigationOffset = document.OffsetOf(symbol.SelectionRange.StartLine, symbol.SelectionRange.StartChar)
                        };
                    }));
                _cache.AddOrUpdate(document, new CachedOutline(version, roots));
                Show(roots);
            });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[outline] Could not retrieve symbols for '{document.Path}': {ex}");
            if (requestSequence == Volatile.Read(ref _requestSequence)
                && ReferenceEquals(_documents.Active, document))
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Clear();
                    _messenger.Send(new StatusMessage($"Couldn't update C# outline: {ex.Message}"));
                });
            }
        }
        finally
        {
            if (ReferenceEquals(_requestCts, cancellation))
                _requestCts = null;
            cancellation.Dispose();
        }
    }

    private void Clear()
    {
        Interlocked.Increment(ref _requestSequence);
        _requestCts?.Cancel();
        _roots = [];
        Types.Clear();
        Members.Clear();
        Breadcrumbs.Clear();
        SelectedType = null;
        SelectedMember = null;
        Placeholder = null;
    }

    /// <summary>Design data: show <paramref name="roots"/> as the outline of <paramref name="document"/>, the caret at <paramref name="caret"/>.</summary>
    internal void ShowSample(OpenDocument document, IReadOnlyList<OutlineNode> roots, int caret)
    {
        _document = document;
        ProjectName = "Contoso.App";
        RaiseShape();
        Show(roots);
        CaretOffset = caret;
        ShowCaret();
    }

    private void Show(IReadOnlyList<OutlineNode> roots)
    {
        _roots = roots;
        _shownSortByName = SortByName;
        Types.Clear();
        foreach (var node in IsXaml ? OutlineTree.Flatten(roots) : Sorted(OutlineTree.Flatten(roots).Where(node => node.IsType)))
            Types.Add(node);
        Placeholder = roots.Count == 0 ? (IsXaml ? "No elements" : "No types or members") : null;
        ShowCaret();
    }

    /// <summary>Select what the caret is in, and lay out the breadcrumbs to it.</summary>
    private void ShowCaret()
    {
        var path = OutlineTree.PathAt(_roots, CaretOffset);
        if (IsXaml)
        {
            Members.Clear();
            SelectedType = path.LastOrDefault();
        }
        else
        {
            var state = OutlineTree.NavigationBar(_roots, CaretOffset);
            SelectedType = state.SelectedType;
            var members = Sorted(state.Members);
            if (!Members.SequenceEqual(members))
            {
                Members.Clear();
                foreach (var member in members)
                    Members.Add(member);
            }
            SelectedMember = state.SelectedMember;
        }

        if (Breadcrumbs.Select(item => item.Node).SequenceEqual(path))
            return;
        Breadcrumbs.Clear();
        for (var index = 0; index < path.Count; index++)
            Breadcrumbs.Add(new BreadcrumbItem(path[index], Neighbours(path[index]), index == 0));
    }

    /// <summary>A breadcrumb's list: the entries beside it (A–Z for C# when sorting).</summary>
    private IReadOnlyList<OutlineNode> Neighbours(OutlineNode node)
        => IsXaml ? node.Parent?.Children ?? _roots : Sorted(node.Parent?.Children ?? _roots);

    /// <summary>C# entries A–Z when <see cref="SortByName"/>, else as they are (file order).</summary>
    private IReadOnlyList<OutlineNode> Sorted(IEnumerable<OutlineNode> nodes)
        => SortByName ? OutlineTree.ByName(nodes) : nodes.ToList();

    /// <summary>Roslyn names members with their type after them ("ProjectOf(string) : string"): just the name and parameters.</summary>
    private static string WithoutType(string name)
    {
        var colon = name.LastIndexOf(" : ", StringComparison.Ordinal);
        return colon > 0 ? name[..colon] : name;
    }

    private static bool IsOutlineKind(int kind)
        => kind is LspSymbolKind.Module or LspSymbolKind.Namespace or LspSymbolKind.Class
            or LspSymbolKind.Method or LspSymbolKind.Property or LspSymbolKind.Field
            or LspSymbolKind.Constructor or LspSymbolKind.Enum or LspSymbolKind.Interface
            or LspSymbolKind.Function or LspSymbolKind.Struct or LspSymbolKind.Event
            or LspSymbolKind.EnumMember;   // not type parameters: they'd be listed as members

    public void Dispose()
    {
        _timer.Stop();
        _requestCts?.Cancel();
        _requestCts?.Dispose();
        _requestCts = null;
        _document?.Document.Changed -= OnTextChanged;
        _settings.PropertyChanged -= OnSettingsChanged;
    }
}
