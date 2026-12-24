using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Models;
using AXamlIDE.Services.Running;
using AXamlIDE.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Launch profiles: the startup project's <c>Properties/launchSettings.json</c> profiles that can run here ("Project"
/// ones), and the one Run and Debug use (its arguments, environment variables, working folder). The toolbar shows a
/// box to pick one only when there's more than one; otherwise the only profile is used, and without the file nothing
/// changes. The choice is remembered per workspace (WorkspaceSession). The file is read again on each Run and Debug,
/// so edits to it count at once.
/// </summary>
public sealed partial class RunViewModel
{
    private string? _rememberedLaunchProfile;   // from .axamlide/, picked once the profiles have loaded
    private int _launchProfilesGeneration;

    /// <summary>The startup project's profiles that can run here, in file order.</summary>
    public ObservableCollection<LaunchProfile> LaunchProfiles { get; } = [];

    /// <summary>The profile Run and Debug use for the startup project (null: none, the program starts plain).</summary>
    [ObservableProperty]
    public partial LaunchProfile? LaunchProfile { get; set; }

    /// <summary>The toolbar's profile box shows: the startup project has more than one profile to choose from.</summary>
    public bool HasLaunchProfileChoice => LaunchProfiles.Count > 1;

    partial void OnLaunchProfileChanged(LaunchProfile? value)
    {
        if (value is not null)
            _rememberedLaunchProfile = value.Name;
        OnPropertyChanged(nameof(StartOrStopToolTip));
    }

    private void LoadLaunchProfiles(StartupProjectItem? project) => LoadLaunchProfilesAsync(project).Forget();

    private async Task LoadLaunchProfilesAsync(StartupProjectItem? project)
    {
        var generation = ++_launchProfilesGeneration;
        var profiles = project is null ? [] : await Task.Run(() => Services.Running.LaunchProfiles.ReadRunnable(project.Path));
        if (generation != _launchProfilesGeneration)
            return;   // another startup project was picked meanwhile

        var keep = LaunchProfile?.Name ?? _rememberedLaunchProfile;
        LaunchProfiles.Clear();
        foreach (var profile in profiles)
            LaunchProfiles.Add(profile);
        LaunchProfile = LaunchProfiles.FirstOrDefault(p => p.Name == keep) ?? LaunchProfiles.FirstOrDefault();
        OnPropertyChanged(nameof(HasLaunchProfileChoice));
    }

    /// <summary>
    /// The profile to start <paramref name="projectPath"/> with, read from its file now: for the startup project the
    /// one picked (by name), for another project (Run/Debug from the explorer) its first.
    /// </summary>
    private LaunchProfile? LaunchProfileFor(string projectPath)
    {
        var profiles = Services.Running.LaunchProfiles.ReadRunnable(projectPath);
        var picked = SamePath(projectPath, StartupProjectPath) ? LaunchProfile?.Name : null;
        return profiles.FirstOrDefault(p => p.Name == picked) ?? profiles.FirstOrDefault();
    }

    /// <summary>The program's environment: the profile's variables, then the IDE's own (preview and hot reload hooks) over them.</summary>
    private static Dictionary<string, string?> WithProfileEnvironment(LaunchProfile? profile, IReadOnlyDictionary<string, string?> ide)
    {
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (profile is not null)
            foreach (var (name, value) in profile.Environment())
                environment[name] = value;
        foreach (var (name, value) in ide)
            environment[name] = value;
        return environment;
    }
}
