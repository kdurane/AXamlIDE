using CommunityToolkit.Mvvm.ComponentModel;

namespace AXamlIDE.ViewModels;

/// <summary>
/// One project in the solution NuGet manager's details pane, as in Visual Studio: a tick (Install and Uninstall act
/// on the ticked projects), the project's name, and the version of the selected package it has.
/// </summary>
public sealed partial class NuGetProjectRow(string path, string name) : ObservableObject
{
    public string Path { get; } = path;
    public string Name { get; } = name;

    [ObservableProperty] public partial bool IsChecked { get; set; }

    /// <summary>The selected package's version in this project, or null when it doesn't reference it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionText))]
    public partial string? InstalledVersion { get; set; }

    public string VersionText => InstalledVersion ?? "";
}
