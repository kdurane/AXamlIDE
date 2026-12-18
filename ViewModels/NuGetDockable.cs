using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Services.NuGet;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using AXamlIDE.Shell;

namespace AXamlIDE.ViewModels;

/// <summary>Which list the NuGet manager shows (Visual Studio's tabs; Consolidate only for a solution).</summary>
public enum NuGetTab { Browse, Installed, Updates, Consolidate }

/// <summary>A choice in the package source box: one source, or "All".</summary>
public sealed record NuGetSourceChoice(string Name, IReadOnlyList<NuGetSource> Sources)
{
    public override string ToString() => Name;
}

/// <summary>
/// The NuGet package manager, as a document tab (Views/NuGetView), like Visual Studio's, for one project or for
/// the whole solution ("Manage NuGet Packages for Solution", with a Consolidate tab and a project list):
///
///   [Browse] [Installed (4)] [Updates (1)] [Consolidate (1)]   search...   [ ] Include prerelease   Source: [nuget.org v]
///   package list                              | details: versions, Install / Update / Uninstall, description...
///
/// Sources and the global packages folder are the user's own (dotnet's NuGet configuration); changes go through
/// <c>dotnet add/remove package</c>. The projects' packages are NuGetDockable.Projects.cs, the details half is
/// NuGetDockable.Details.cs, the Updates tab's ticks NuGetDockable.Updates.cs. Opened by NuGetManager.
/// </summary>
public sealed partial class NuGetDockable : PageDockable
{
    private const int PageSize = 50;
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(300);

    private readonly NuGetService _nuget;
    private readonly IMessenger _messenger;
    private readonly Dictionary<string, string> _latest = new(StringComparer.OrdinalIgnoreCase);
    private NuGetVulnerabilityIndex _vulnerabilities = NuGetVulnerabilityIndex.Empty;
    private CancellationTokenSource _listCts = new();
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>The manager for one project.</summary>
    public NuGetDockable(string projectPath, NuGetService nuget, IMessenger messenger)
        : this([projectPath], solutionPath: null, nuget, messenger)
    {
    }

    /// <summary>The manager for a solution's projects (or, for an opened folder, the projects found in it).</summary>
    public static NuGetDockable ForSolution(string solutionPath, IReadOnlyList<string> projectPaths, NuGetService nuget, IMessenger messenger)
        => new(projectPaths, solutionPath, nuget, messenger);

    private NuGetDockable(IReadOnlyList<string> projectPaths, string? solutionPath, NuGetService nuget, IMessenger messenger)
    {
        _nuget = nuget;
        _messenger = messenger;
        _projects = [.. projectPaths.Select(path => new ProjectPackages(path))];
        IsSolution = solutionPath is not null;
        ScopePath = solutionPath ?? projectPaths[0];
        ScopeName = Path.GetFileNameWithoutExtension(ScopePath.TrimEnd('/', '\\'));
        Id = IsSolution ? SolutionId : IdFor(ScopePath);
        Title = IsSolution ? "NuGet: Solution" : $"NuGet: {ScopeName}";
        CanPin = false;
        foreach (var project in _projects)
        {
            var row = new NuGetProjectRow(project.Path, project.Name);
            row.PropertyChanged += OnProjectRowChanged;
            ProjectRows.Add(row);
        }
        if (!Avalonia.Controls.Design.IsDesignMode)   // the designer's sample (SampleData/DesignData) fills it instead
            InitializeAsync().Forget();
    }

    public static string IdFor(string projectPath) => "nuget:" + projectPath;
    public const string SolutionId = "nuget:solution";

    /// <summary>For the whole solution: packages are per project, picked in the details pane's project list.</summary>
    public bool IsSolution { get; }
    public bool IsProject => !IsSolution;

    /// <summary>The project, or the solution file (or folder).</summary>
    public string ScopePath { get; }
    public string ScopeName { get; }

    /// <summary>"Project: AXamlIDE" or "Solution: AXamlIDE" (top right).</summary>
    public string ScopeText => IsSolution ? $"Solution: {ScopeName} ({_projects.Count} projects)" : $"Project: {ScopeName}";

    /// <summary>Where nuget.config (sources, packages folder) is looked up from.</summary>
    private string ConfigDirectory => File.Exists(ScopePath) ? Path.GetDirectoryName(ScopePath)! : ScopePath;

    public ObservableCollection<NuGetSourceChoice> SourceChoices { get; } = [];
    public ObservableCollection<NuGetPackageRow> Packages { get; } = [];

    [ObservableProperty] public partial NuGetTab Tab { get; set; } = NuGetTab.Browse;
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial bool IncludePrerelease { get; set; }

    /// <summary>The Installed tab lists only packages with known vulnerabilities (Visual Studio's "Show only vulnerable").</summary>
    [ObservableProperty] public partial bool ShowOnlyVulnerable { get; set; }

    [ObservableProperty] public partial NuGetSourceChoice? SelectedSource { get; set; }
    [ObservableProperty] public partial NuGetPackageRow? SelectedPackage { get; set; }

    /// <summary>The list is loading (a progress bar shows).</summary>
    [ObservableProperty] public partial bool IsLoading { get; set; }

    /// <summary>Shown instead of the list: nothing found, offline...</summary>
    [ObservableProperty] public partial string? ListMessage { get; set; }

    /// <summary>
    /// Projects that wouldn't restore, with NuGet's errors (a version clash, say): shown above the list, since their
    /// packages can't be listed until it's fixed.
    /// </summary>
    [ObservableProperty] public partial string? RestoreProblem { get; set; }

    [ObservableProperty] public partial int InstalledCount { get; set; }
    [ObservableProperty] public partial int UpdatesCount { get; set; }

    /// <summary>Packages installed at different versions in different projects (the Consolidate tab).</summary>
    [ObservableProperty] public partial int ConsolidateCount { get; set; }

    /// <summary>Installed packages (direct or transitive) with known vulnerabilities: the Installed tab gets a warning.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVulnerablePackages), nameof(VulnerableTip))]
    public partial int VulnerableCount { get; set; }

    public bool HasVulnerablePackages => VulnerableCount > 0;

    public string VulnerableTip => $"{VulnerableCount} installed package{(VulnerableCount == 1 ? " has" : "s have")} known vulnerabilities";

    public string InstalledHeader => InstalledCount > 0 ? $"Installed ({InstalledCount})" : "Installed";
    public string UpdatesHeader => UpdatesCount > 0 ? $"Updates ({UpdatesCount})" : "Updates";
    public string ConsolidateHeader => ConsolidateCount > 0 ? $"Consolidate ({ConsolidateCount})" : "Consolidate";

    /// <summary><see cref="Tab"/> as the view's tab strip index (Browse, Installed, Updates, Consolidate).</summary>
    public int TabIndex
    {
        get => (int)Tab;
        set
        {
            // The strip reports -1 (nothing selected) while it rebuilds; answering that would loop.
            if (Enum.IsDefined((NuGetTab)value))
                Tab = (NuGetTab)value;
        }
    }

    public bool IsUpdatesTab => Tab == NuGetTab.Updates;
    public bool IsInstalledTab => Tab == NuGetTab.Installed;

    private IReadOnlyList<NuGetSource> Sources => SelectedSource?.Sources ?? [];

    partial void OnInstalledCountChanged(int value) => OnPropertyChanged(nameof(InstalledHeader));
    partial void OnConsolidateCountChanged(int value) => OnPropertyChanged(nameof(ConsolidateHeader));
    partial void OnUpdatesCountChanged(int value)
    {
        OnPropertyChanged(nameof(UpdatesHeader));
        UpdateAllCommand.NotifyCanExecuteChanged();
    }

    partial void OnTabChanged(NuGetTab value)
    {
        OnPropertyChanged(nameof(TabIndex));
        OnPropertyChanged(nameof(IsUpdatesTab));
        OnPropertyChanged(nameof(IsInstalledTab));
        OnChecksChanged();
        ReloadListAsync(delay: false).Forget();
    }

    partial void OnSearchTextChanged(string value) => ReloadListAsync(delay: true).Forget();
    partial void OnSelectedSourceChanged(NuGetSourceChoice? value) => RefreshAsync().Forget();
    partial void OnIncludePrereleaseChanged(bool value) => RefreshAsync().Forget();
    partial void OnShowOnlyVulnerableChanged(bool value) => ReloadListAsync(delay: false).Forget();

    // ---------------------------------------------------------------- loading

    private async Task InitializeAsync()
    {
        IsLoading = true;
        try
        {
            var sources = await _nuget.GetSourcesAsync(ConfigDirectory, _lifetime.Token);
            if (sources.Count > 1)
                SourceChoices.Add(new NuGetSourceChoice("All", sources));
            foreach (var source in sources)
                SourceChoices.Add(new NuGetSourceChoice(source.Name, [source]));
            if (SourceChoices.Count == 0)
            {
                ListMessage = "No package sources are configured (dotnet nuget list source).";
                return;
            }
            SelectedSource = SourceChoices[0];   // loads everything
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ListMessage = "Couldn't read the NuGet configuration: " + ex.Message;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Re-read what the projects have installed and what's newest, then the list.</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        await RefreshInstalledAsync();
        await ReloadListAsync(delay: false);
    }

    private async Task RefreshInstalledAsync()
    {
        var ct = _lifetime.Token;
        try
        {
            var vulnerabilities = _nuget.GetVulnerabilitiesAsync(Sources, ct);   // downloads alongside the rest
            await LoadProjectsAsync(ct);
            InstalledCount = InstalledIds.Count();
            ConsolidateCount = InstalledIds.Count(IsMixed);

            var latest = await Task.WhenAll(InstalledIds.ToList().Select(async id =>
            {
                try
                {
                    var prerelease = IncludePrerelease || NuGetVersion.TryParse(LowestInstalled(id)) is { IsPrerelease: true };
                    return (Id: id, Version: (await _nuget.GetLatestAsync(Sources, id, prerelease, ct))?.Original);
                }
                catch (HttpRequestException)
                {
                    return (Id: id, Version: (string?)null);
                }
            }));
            _latest.Clear();
            foreach (var (id, version) in latest)
                if (version is not null)
                    _latest[id] = version;

            UpdatesCount = InstalledIds.Count(HasUpdate);

            _vulnerabilities = await vulnerabilities;
            VulnerableCount = InstalledIds.Count(id => VulnerabilitiesOf(id).Count > 0)
                              + TransitivePackages().Count(package => _vulnerabilities.Find(package.Id, package.Version).Count > 0);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ListMessage = "Couldn't list the packages: " + ex.Message;
        }
    }

    /// <summary>Fill the list for the tab (Browse searches the sources; the others filter locally).</summary>
    private async Task ReloadListAsync(bool delay)
    {
        _listCts.Cancel();
        _listCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var ct = _listCts.Token;
        var keep = SelectedPackage?.Id;

        try
        {
            if (delay)
                await Task.Delay(SearchDelay, ct);   // wait for typing to pause
            IsLoading = true;
            ListMessage = null;

            var rows = Tab == NuGetTab.Browse ? await SearchRowsAsync(ct) : InstalledRows();
            ct.ThrowIfCancellationRequested();

            Packages.Clear();
            foreach (var row in rows)
            {
                row.IsChecked = _checkedIds.Contains(row.Id);
                row.PropertyChanged += OnRowPropertyChanged;
                Packages.Add(row);
            }
            OnChecksChanged();
            ListMessage = Packages.Count > 0 || RestoreProblem is not null && Tab != NuGetTab.Browse ? null : Tab switch
            {
                NuGetTab.Browse => SearchText.Length > 0 ? $"No packages found for \"{SearchText}\"." : "No packages found.",
                NuGetTab.Installed => ShowOnlyVulnerable ? "No installed packages have known vulnerabilities." : "No packages installed.",
                NuGetTab.Consolidate => "Every package is on the same version in all the projects.",
                _ => "All packages are up to date."
            };
            SelectedPackage = Packages.FirstOrDefault(row => row.Id.Equals(keep, StringComparison.OrdinalIgnoreCase))
                              ?? Packages.FirstOrDefault(row => !row.IsHeader);

            foreach (var row in rows.Where(row => !row.IsHeader))
                LoadRowExtrasAsync(row, ct).Forget();
        }
        catch (OperationCanceledException)
        {
        }
        catch (HttpRequestException ex)
        {
            Packages.Clear();
            ListMessage = $"Couldn't reach {SelectedSource?.Name}: {ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsLoading = false;
        }
    }

    private async Task<List<NuGetPackageRow>> SearchRowsAsync(CancellationToken ct)
    {
        var results = await _nuget.SearchAsync(Sources, SearchText.Trim(), IncludePrerelease, 0, PageSize, ct);
        return [.. results.Select(result =>
        {
            var row = NuGetPackageRow.From(result);
            row.InstalledVersion = LowestInstalled(result.Id);
            row.InstalledVersions = MixedVersionsText(result.Id);
            if (_latest.TryGetValue(result.Id, out var latest))
                row.LatestVersion = latest;
            MarkVulnerabilities(row);
            return row;
        })];
    }

    /// <summary>
    /// The installed packages for the tab (Updates: those with a newer version; Consolidate: those on different
    /// versions in different projects). The Installed tab then lists the transitive ones under their own heading,
    /// as Visual Studio does (Updates leaves them out: updating the top-level package brings its dependencies along).
    /// </summary>
    private List<NuGetPackageRow> InstalledRows()
    {
        var onlyVulnerable = Tab == NuGetTab.Installed && ShowOnlyVulnerable;
        var rows = InstalledIds
            .Where(id => Tab switch
            {
                NuGetTab.Updates => HasUpdate(id),
                NuGetTab.Consolidate => IsMixed(id),
                _ => true
            })
            .Where(Matches)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(id => MarkVulnerabilities(new NuGetPackageRow(id)
            {
                InstalledVersion = LowestInstalled(id),
                InstalledVersions = MixedVersionsText(id),
                LatestVersion = _latest.GetValueOrDefault(id)
            }))
            .Where(row => !onlyVulnerable || row.IsVulnerable)
            .ToList();

        if (Tab == NuGetTab.Installed)
        {
            var transitive = TransitivePackages().Where(package => Matches(package.Id))
                .Select(package => MarkVulnerabilities(NuGetPackageRow.From(package)))
                .Where(row => !onlyVulnerable || row.IsVulnerable)
                .ToList();
            if (transitive.Count > 0)
            {
                rows.Add(NuGetPackageRow.Header($"Transitive packages ({transitive.Count})"));
                rows.AddRange(transitive);
            }
        }
        return rows;
    }

    private bool Matches(string id) => SearchText.Length == 0 || id.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Flag the row with the known vulnerabilities of the version(s) it shows.</summary>
    private NuGetPackageRow MarkVulnerabilities(NuGetPackageRow row)
    {
        row.Vulnerabilities = row.IsTransitive || !InstalledIds.Contains(row.Id, StringComparer.OrdinalIgnoreCase)
            ? _vulnerabilities.Find(row.Id, row.VulnerableVersion)
            : VulnerabilitiesOf(row.Id);
        return row;
    }

    /// <summary>The row's icon, and (for installed rows) its description and authors from the local package.</summary>
    private async Task LoadRowExtrasAsync(NuGetPackageRow row, CancellationToken ct)
    {
        try
        {
            string? localIcon = null;
            if (row.InstalledVersion is { } installed)
            {
                var details = await _nuget.GetLocalDetailsAsync(ConfigDirectory, row.Id, installed, ct);
                row.Description ??= details?.Description;
                row.Authors ??= details?.Authors;
                row.IconUrl ??= details?.IconUrl;
                localIcon = details?.LocalIconPath;
            }
            row.IconData = await _nuget.GetIconAsync(localIcon, row.IconUrl);
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---------------------------------------------------------------- lifetime

    public override void Dispose()
    {
        _lifetime.Cancel();
        _listCts.Cancel();
        _detailsCts.Cancel();
    }
}
