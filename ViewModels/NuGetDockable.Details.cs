using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Services.NuGet;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using AXamlIDE.Shell;

namespace AXamlIDE.ViewModels;

/// <summary>
/// The NuGet manager's details pane: the selected package's versions, the chosen version's details, and
/// Install / Update / Downgrade / Uninstall (dotnet add / remove package, then everything is re-read).
/// For a solution, the pane lists the projects with the version each has, and Install / Uninstall act on the
/// ticked ones (as Visual Studio's solution manager does).
/// </summary>
public sealed partial class NuGetDockable
{
    private CancellationTokenSource _detailsCts = new();

    public ObservableCollection<string> Versions { get; } = [];

    /// <summary>The solution's projects, with the selected package's version in each (solution only).</summary>
    public ObservableCollection<NuGetProjectRow> ProjectRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrimaryActionText))]
    [NotifyCanExecuteChangedFor(nameof(InstallSelectedCommand))]
    public partial string? SelectedVersion { get; set; }

    /// <summary>The ticked projects (solution): what Install and Uninstall act on.</summary>
    private IEnumerable<NuGetProjectRow> TickedProjects => ProjectRows.Where(project => project.IsChecked);

    [ObservableProperty] public partial NuGetPackageDetails? Details { get; set; }
    [ObservableProperty] public partial byte[]? DetailsIcon { get; set; }
    [ObservableProperty] public partial bool IsLoadingDetails { get; set; }

    /// <summary>An install / update / uninstall is running.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallSelectedCommand), nameof(UninstallSelectedCommand), nameof(UpdateAllCommand), nameof(UpdateCheckedCommand), nameof(UninstallFromProjectsCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>What the last change printed when it failed (shown under the buttons).</summary>
    [ObservableProperty] public partial string? ActionError { get; set; }

    /// <summary>The installed version of the selected package, or null (and always null for a solution: see the project list).</summary>
    public string? SelectedInstalledVersion => IsSolution ? null : SelectedPackage?.InstalledVersion;

    /// <summary>"Install", "Update", "Downgrade", or "Installed" when the chosen version is the one installed.</summary>
    public string PrimaryActionText
    {
        get
        {
            if (IsSolution || SelectedInstalledVersion is null)
                return "Install";
            var installed = NuGetVersion.TryParse(SelectedInstalledVersion);
            var chosen = NuGetVersion.TryParse(SelectedVersion);
            if (installed is null || chosen is null || chosen.Equals(installed))
                return "Installed";
            return chosen > installed ? "Update" : "Downgrade";
        }
    }

    public string DependenciesText => Details is not { DependencyGroups.Count: > 0 } details
        ? "No dependencies"
        : string.Join(Environment.NewLine + Environment.NewLine, details.DependencyGroups.Select(group =>
            group.TargetFramework + Environment.NewLine + (group.Dependencies.Count == 0
                ? "    No dependencies"
                : string.Join(Environment.NewLine, group.Dependencies.Select(d => $"    {d.Id} ({d.Range ?? "any"})")))));

    public string? LicenseText => Details?.LicenseExpression ?? (Details?.LicenseUrl is null ? null : "View licence");
    public string? LicenseLink => Details?.LicenseExpression is { } expression
        ? $"https://licenses.nuget.org/{Uri.EscapeDataString(expression)}"
        : Details?.LicenseUrl;
    public string? PublishedText => Details?.Published?.ToLocalTime().ToString("d MMMM yyyy");
    public string? TagsText => Details is { Tags.Count: > 0 } d ? string.Join(", ", d.Tags) : null;
    /// <summary>
    /// The chosen version's known vulnerabilities: the feed's own list, else the vulnerability data (which also
    /// covers details read from the local package folder).
    /// </summary>
    public string? VulnerabilitiesText
    {
        get
        {
            if (Details is not { } details)
                return null;
            var vulnerabilities = details.Vulnerabilities.Count > 0
                ? details.Vulnerabilities
                : _vulnerabilities.Find(details.Id, details.Version);
            return vulnerabilities.Count > 0
                ? "Known vulnerabilities:" + Environment.NewLine + string.Join(Environment.NewLine, vulnerabilities.OrderByDescending(v => v.Severity))
                : null;
        }
    }

    partial void OnDetailsChanged(NuGetPackageDetails? value)
    {
        OnPropertyChanged(nameof(DependenciesText));
        OnPropertyChanged(nameof(LicenseText));
        OnPropertyChanged(nameof(LicenseLink));
        OnPropertyChanged(nameof(PublishedText));
        OnPropertyChanged(nameof(TagsText));
        OnPropertyChanged(nameof(VulnerabilitiesText));
    }

    partial void OnSelectedPackageChanged(NuGetPackageRow? value)
    {
        OnPropertyChanged(nameof(SelectedInstalledVersion));
        OnPropertyChanged(nameof(PrimaryActionText));
        UninstallSelectedCommand.NotifyCanExecuteChanged();
        ActionError = null;
        FillProjectRows(value);
        LoadVersionsAsync(value).Forget();
    }

    /// <summary>
    /// The selected package's version in each project. Ticked: the projects that have it (on Browse, none), so
    /// Consolidate and Update are one click; a tick the user changes stays until another package is chosen.
    /// </summary>
    private void FillProjectRows(NuGetPackageRow? row)
    {
        if (!IsSolution)
            return;
        foreach (var projectRow in ProjectRows)
        {
            var project = _projects.First(p => p.Path == projectRow.Path);
            projectRow.InstalledVersion = row is null || row.IsTransitive ? null : project.VersionOf(row.Id);
            projectRow.IsChecked = Tab != NuGetTab.Browse && projectRow.InstalledVersion is not null;
        }
    }

    private void OnProjectRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(NuGetProjectRow.IsChecked) or nameof(NuGetProjectRow.InstalledVersion)))
            return;
        InstallSelectedCommand.NotifyCanExecuteChanged();
        UninstallFromProjectsCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedVersionChanged(string? value) => LoadDetailsAsync(SelectedPackage, value).Forget();

    // ---------------------------------------------------------------- loading

    private async Task LoadVersionsAsync(NuGetPackageRow? row)
    {
        _detailsCts.Cancel();
        _detailsCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var ct = _detailsCts.Token;

        SelectedVersion = null;   // so the same version string on the next package still loads its details
        Versions.Clear();
        Details = null;
        DetailsIcon = row?.IconData;
        if (row is null)
            return;

        IsLoadingDetails = true;
        try
        {
            var prerelease = IncludePrerelease || NuGetVersion.TryParse(row.InstalledVersion) is { IsPrerelease: true };
            var versions = (await _nuget.GetVersionsAsync(Sources, row.Id, prerelease, ct)).Select(v => v.Original).ToList();
            ct.ThrowIfCancellationRequested();
            var installedVersions = IsSolution && !row.IsTransitive
                ? ProjectsWith(row.Id).Select(pair => pair.Version).ToList()
                : row.InstalledVersion is { } only ? [only] : [];
            foreach (var installed in installedVersions.Where(v => !versions.Contains(v, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase))
                versions.Insert(0, installed);   // from a source we can't browse, or unlisted
            foreach (var version in versions)
                Versions.Add(version);

            // Like Visual Studio: Updates offers the newest; otherwise show what's installed (for a solution, the
            // newest any project has, which is what Consolidate brings the others up to), else the newest.
            var current = IsSolution && !row.IsTransitive ? HighestInstalled(row.Id) ?? row.InstalledVersion : row.InstalledVersion;
            SelectedVersion = Tab == NuGetTab.Updates || current is null
                ? row.LatestVersion is { } latest && Versions.Contains(latest) ? latest : Versions.FirstOrDefault()
                : current;
        }
        catch (OperationCanceledException)
        {
        }
        catch (HttpRequestException ex)
        {
            ActionError = "Couldn't read the versions: " + ex.Message;
            if (row.InstalledVersion is { } installed)
            {
                Versions.Add(installed);
                SelectedVersion = installed;
            }
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsLoadingDetails = false;
        }
    }

    private async Task LoadDetailsAsync(NuGetPackageRow? row, string? version)
    {
        if (row is null || version is null)
        {
            Details = null;
            return;
        }

        var ct = _detailsCts.Token;
        try
        {
            var details = await _nuget.GetDetailsAsync(Sources, ConfigDirectory, row.Id, version, ct);
            if (ct.IsCancellationRequested || !ReferenceEquals(row, SelectedPackage) || version != SelectedVersion)
                return;
            Details = details;
            DetailsIcon = await _nuget.GetIconAsync(details?.LocalIconPath, details?.IconUrl ?? row.IconUrl) ?? row.IconData;
        }
        catch (OperationCanceledException)
        {
        }
        catch (HttpRequestException ex)
        {
            ActionError = "Couldn't read the package details: " + ex.Message;
        }
    }

    // ---------------------------------------------------------------- changing the project

    /// <summary>Install the chosen version, or change the installed one to it.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallSelected))]
    private async Task InstallSelectedAsync()
    {
        if (SelectedPackage is not { } row || SelectedVersion is not { } version)
            return;
        if (IsSolution)
        {
            await InstallInProjectsAsync(row.Id, version);
            return;
        }
        var verb = PrimaryActionText;
        await ChangeAsync($"{verb} {row.Id} {version}",
            ct => _nuget.InstallAsync(ProjectPath, row.Id, version, ct),
            $"{(verb switch
            {
                "Install" => "Installed",
                "Update" => "Updated",
                _ => "Downgraded"
            })} {row.Id} to {version}.");
    }

    private bool CanInstallSelected() => !IsBusy && SelectedPackage is not null && SelectedVersion is not null
                                         && (IsSolution
                                             ? TickedProjects.Any(project => !SameVersion(project.InstalledVersion, SelectedVersion))
                                             : PrimaryActionText != "Installed");

    /// <summary>Solution: put the version in every ticked project that hasn't it (install, update, downgrade or consolidate).</summary>
    private async Task InstallInProjectsAsync(string id, string version)
    {
        var targets = TickedProjects.Where(project => !SameVersion(project.InstalledVersion, version)).ToList();
        if (targets.Count == 0)
            return;
        var where = targets.Count == 1 ? targets[0].Name : $"{targets.Count} projects";
        await ChangeAsync($"Install {id} {version} in {where}", async ct =>
        {
            foreach (var project in targets)
            {
                var result = await _nuget.InstallAsync(project.Path, id, version, ct);
                if (!result.Succeeded)
                    return result with { Output = $"{project.Name}:{Environment.NewLine}{result.Output}" };
            }
            return new NuGetChangeResult(true, "");
        }, $"Installed {id} {version} in {where}.");
    }

    /// <summary>Solution: remove the package from the ticked projects that have it.</summary>
    [RelayCommand(CanExecute = nameof(CanUninstallFromProjects))]
    private async Task UninstallFromProjectsAsync()
    {
        if (SelectedPackage is not { } row)
            return;
        var targets = TickedProjects.Where(project => project.InstalledVersion is not null).ToList();
        if (targets.Count == 0)
            return;
        var where = targets.Count == 1 ? targets[0].Name : $"{targets.Count} projects";
        await ChangeAsync($"Uninstall {row.Id} from {where}", async ct =>
        {
            foreach (var project in targets)
            {
                var result = await _nuget.UninstallAsync(project.Path, row.Id, ct);
                if (!result.Succeeded)
                    return result with { Output = $"{project.Name}:{Environment.NewLine}{result.Output}" };
            }
            return new NuGetChangeResult(true, "");
        }, $"Uninstalled {row.Id} from {where}.");
    }

    private bool CanUninstallFromProjects() => !IsBusy && IsSolution && TickedProjects.Any(project => project.InstalledVersion is not null);

    [RelayCommand(CanExecute = nameof(CanUninstallSelected))]
    private async Task UninstallSelectedAsync()
    {
        if (SelectedPackage is not { } row)
            return;
        await ChangeAsync($"Uninstall {row.Id}", ct => _nuget.UninstallAsync(ProjectPath, row.Id, ct), $"Uninstalled {row.Id}.");
    }

    // A transitive package isn't in the project file: it goes when the packages that bring it in do.
    private bool CanUninstallSelected() => !IsBusy && !IsSolution && SelectedPackage is { IsInstalled: true, IsTransitive: false };

    /// <summary>Run a dotnet change, report it, then re-read the installed packages and the list.</summary>
    private async Task ChangeAsync(string what, Func<CancellationToken, Task<NuGetChangeResult>> change, string done)
    {
        IsBusy = true;
        ActionError = null;
        _messenger.Send(new StatusMessage($"NuGet: {what}..."));
        try
        {
            var result = await change(_lifetime.Token);
            var error = result.Succeeded ? null : ErrorLines(result.Output);

            // Busy until the list shows the change (and the error isn't cleared by the reselection).
            await RefreshAsync();
            ActionError = error;
            _messenger.Send(new StatusMessage(result.Succeeded
                ? $"NuGet: {done}"
                : $"NuGet: {what} failed (details in the NuGet tab)."));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ActionError = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The error lines of dotnet's output (it's chatty), or all of it when none are marked.</summary>
    private static string ErrorLines(string output)
    {
        var errors = output.Split('\n').Select(line => line.Trim())
            .Where(line => line.Contains("error", StringComparison.OrdinalIgnoreCase)).ToList();
        return errors.Count > 0 ? string.Join(Environment.NewLine, errors) : output.Trim();
    }
}
