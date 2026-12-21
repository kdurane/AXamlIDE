using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Services.NuGet;

namespace AXamlIDE.ViewModels;

/// <summary>
/// The NuGet manager's projects (one, or the solution's) and what each has installed, read with
/// <c>dotnet list package</c> and project.assets.json. A project that won't restore (a version clash between
/// projects, say) is restored once to get NuGet's errors, which show above the list.
/// The list shows each package once: its lowest installed version (so an update shows when any project is behind),
/// and all of them when the projects differ.
/// </summary>
public sealed partial class NuGetDockable
{
    /// <summary>How many projects are read at once (each is a dotnet process).</summary>
    private const int ParallelProjects = 4;

    private sealed class ProjectPackages(string path)
    {
        public string Path { get; } = path;
        public string Name { get; } = System.IO.Path.GetFileNameWithoutExtension(path);
        public Dictionary<string, InstalledPackage> Installed { get; } = [with(StringComparer.OrdinalIgnoreCase)];
        public IReadOnlyList<TransitivePackage> Transitive { get; set; } = [];

        public string? VersionOf(string id)
            => Installed.TryGetValue(id, out var package) ? package.ResolvedVersion ?? package.RequestedVersion : null;
    }

    private readonly List<ProjectPackages> _projects;

    private async Task LoadProjectsAsync(CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(ParallelProjects);
        var problems = await Task.WhenAll(_projects.Select(async project =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return await LoadProjectAsync(project, ct);
            }
            finally
            {
                gate.Release();
            }
        }));

        var failed = problems.Where(problem => problem is not null).ToList();
        RestoreProblem = failed.Count == 0 ? null : string.Join(Environment.NewLine + Environment.NewLine, failed);
    }

    /// <summary>Read one project's packages; the problem to show when it can't be read, else null.</summary>
    private async Task<string?> LoadProjectAsync(ProjectPackages project, CancellationToken ct)
    {
        var installed = await _nuget.GetInstalledAsync(project.Path, ct);
        string? problem = null;
        if (installed.Problem is not null)
        {
            // Not restored yet, or restore fails: restoring says which (and fixes the first).
            var restore = await _nuget.RestoreAsync(project.Path, ct);
            if (restore.Succeeded)
                installed = await _nuget.GetInstalledAsync(project.Path, ct);
            else
            {
                var errors = NuGetCli.RestoreErrors(restore.Output);
                problem = $"{project.Name} doesn't restore, so its packages can't be listed:" + Environment.NewLine
                          + (errors.Count > 0 ? string.Join(Environment.NewLine, errors) : installed.Problem);
            }
        }

        project.Installed.Clear();
        foreach (var package in installed.Packages)
            project.Installed[package.Id] = package;
        project.Transitive = await _nuget.GetTransitiveAsync(project.Path, ct);
        return problem;
    }

    // ---------------------------------------------------------------- across the projects

    /// <summary>Every package some project references directly.</summary>
    private IEnumerable<string> InstalledIds
        => _projects.SelectMany(project => project.Installed.Keys).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>The distinct versions the projects have of a package, oldest first.</summary>
    private List<NuGetVersion> InstalledVersionsOf(string id)
        => [.. _projects.Select(project => NuGetVersion.TryParse(project.VersionOf(id))).OfType<NuGetVersion>().Distinct().Order()];

    private string? LowestInstalled(string id)
        => InstalledVersionsOf(id).FirstOrDefault()?.Original ?? _projects.Select(project => project.VersionOf(id)).FirstOrDefault(v => v is not null);

    private string? HighestInstalled(string id) => InstalledVersionsOf(id).LastOrDefault()?.Original ?? LowestInstalled(id);

    /// <summary>Different projects have different versions of it (Consolidate).</summary>
    private bool IsMixed(string id) => InstalledVersionsOf(id).Count > 1;

    /// <summary>"3.0.1, 3.0.2" when the projects differ, else null.</summary>
    private string? MixedVersionsText(string id)
        => InstalledVersionsOf(id) is { Count: > 1 } versions ? string.Join(", ", versions.Select(v => v.Original)) : null;

    /// <summary>Some project has an older version than the newest on the sources.</summary>
    private bool HasUpdate(string id)
        => _latest.TryGetValue(id, out var latestText)
           && NuGetVersion.TryParse(latestText) is { } latest
           && InstalledVersionsOf(id) is [var lowest, ..]
           && latest > lowest;

    /// <summary>The known vulnerabilities of every installed version of a package, worst first.</summary>
    private IReadOnlyList<NuGetVulnerability> VulnerabilitiesOf(string id)
        => [.. InstalledVersionsOf(id).SelectMany(version => _vulnerabilities.Find(id, version.Original))
            .Distinct().OrderByDescending(vulnerability => vulnerability.Severity)];

    /// <summary>
    /// The packages the projects only get through other packages, merged (one a package id, with every package
    /// that brings it in); left out when some project references it directly.
    /// </summary>
    private List<TransitivePackage> TransitivePackages()
    {
        var direct = InstalledIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. _projects.SelectMany(project => project.Transitive)
            .Where(package => !direct.Contains(package.Id))
            .GroupBy(package => package.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new TransitivePackage(group.First().Id,
                group.Select(package => NuGetVersion.TryParse(package.Version)).OfType<NuGetVersion>().Min()?.Original ?? group.First().Version,
                [.. group.SelectMany(package => package.ReferencedBy).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)]))];
    }

    /// <summary>The projects that reference a package directly, with their version.</summary>
    private IEnumerable<(ProjectPackages Project, string Version)> ProjectsWith(string id)
        => _projects.Select(project => (project, project.VersionOf(id))).Where(pair => pair.Item2 is not null)!;

    /// <summary>The path of the project the manager is for (project mode).</summary>
    private string ProjectPath => _projects[0].Path;

    private static bool SameVersion(string? a, string? b)
        => NuGetVersion.TryParse(a) is { } x && NuGetVersion.TryParse(b) is { } y ? x.Equals(y) : string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
