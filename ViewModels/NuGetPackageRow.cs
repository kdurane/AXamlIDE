using System.Collections.Generic;
using System.Linq;
using AXamlIDE.Services.NuGet;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AXamlIDE.ViewModels;

/// <summary>
/// One line of the NuGet manager's list: a search result (Browse), an installed package (Installed / Updates), a
/// transitive package (Installed, under its own heading) or that heading.
/// Installed and latest versions are filled in as they're known; the icon loads in the background.
/// </summary>
public sealed partial class NuGetPackageRow(string id) : ObservableObject
{
    public string Id { get; } = id;

    /// <summary>A section title in the list ("Transitive packages (12)"), not a package: Id is its text.</summary>
    public bool IsHeader { get; init; }

    /// <summary>Installed through other packages, not referenced by the project (can't be uninstalled on its own).</summary>
    public bool IsTransitive { get; init; }

    /// <summary>The row's tooltip for a transitive package: "Transitively referenced by:" and the packages, one a line.</summary>
    public string? ReferencedByText { get; init; }

    [ObservableProperty] public partial string? Authors { get; set; }
    [ObservableProperty] public partial string? Description { get; set; }
    [ObservableProperty] public partial long? TotalDownloads { get; set; }
    [ObservableProperty] public partial bool IsVerified { get; set; }
    [ObservableProperty] public partial string? IconUrl { get; set; }
    [ObservableProperty] public partial byte[]? IconData { get; set; }

    /// <summary>Ticked for "Update Selected" (the Updates tab's check boxes).</summary>
    [ObservableProperty] public partial bool IsChecked { get; set; }

    /// <summary>The version the project has (resolved by restore), or null when it isn't installed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstalled), nameof(HasUpdate), nameof(VersionText))]
    public partial string? InstalledVersion { get; set; }

    /// <summary>The newest version on the sources (stable unless prereleases are included).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(VersionText))]
    public partial string? LatestVersion { get; set; }

    public bool IsInstalled => InstalledVersion is not null;

    /// <summary>
    /// "3.0.1, 3.0.2" when the solution's projects have different versions (InstalledVersion is then the lowest);
    /// null otherwise.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMixed), nameof(VersionText))]
    public partial string? InstalledVersions { get; set; }

    /// <summary>The projects have different versions: the list tags it "multiple versions" (Consolidate).</summary>
    public bool IsMixed => InstalledVersions is not null;

    /// <summary>
    /// Known vulnerabilities of the version the row is about (the installed one, else the newest), worst first,
    /// as Visual Studio flags them in its list.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVulnerable), nameof(IsSeverelyVulnerable), nameof(VulnerableLabel), nameof(VulnerabilityTip))]
    public partial IReadOnlyList<NuGetVulnerability> Vulnerabilities { get; set; } = [];

    public bool IsVulnerable => Vulnerabilities.Count > 0;

    /// <summary>The worst is high or critical: the flag is in the error colour rather than the warning one.</summary>
    public bool IsSeverelyVulnerable => Vulnerabilities is [{ IsSevere: true }, ..];

    /// <summary>The list's tag under the version: "high severity vulnerability" (the worst one).</summary>
    public string? VulnerableLabel => Vulnerabilities is [var worst, ..] ? $"{worst.SeverityName.ToLowerInvariant()} severity vulnerability" : null;

    /// <summary>The flag's tooltip: which version, and each advisory.</summary>
    public string? VulnerabilityTip => IsVulnerable
        ? $"{Id} {VulnerableVersion} has known vulnerabilities:\n" + string.Join("\n", Vulnerabilities)
        : null;

    /// <summary>The version whose vulnerabilities the row shows.</summary>
    public string? VulnerableVersion => InstalledVersion ?? LatestVersion;

    /// <summary>The list's tag under the version: "installed", or "transitive" for one that came with another package.</summary>
    public string InstalledLabel => IsTransitive ? "transitive" : "installed";

    public bool HasUpdate => NuGetVersion.TryParse(InstalledVersion) is { } installed
                             && NuGetVersion.TryParse(LatestVersion) is { } latest
                             && latest > installed;

    /// <summary>
    /// What the list shows on the right: "1.2.0", "1.2.0 → 1.3.0" when there's an update, and every installed
    /// version when the projects differ ("1.1.0, 1.2.0 → 1.3.0").
    /// </summary>
    public string VersionText
    {
        get
        {
            var installed = InstalledVersions ?? InstalledVersion;
            // Mixed with the newest among them already ("12.1.4, 12.2.2"): no arrow to a version that's listed.
            var newestIsListed = InstalledVersions?.Split(", ").Any(v => NuGetVersion.TryParse(v) is { } listed && listed == NuGetVersion.TryParse(LatestVersion)) == true;
            return HasUpdate && !newestIsListed ? $"{installed} → {LatestVersion}" : installed ?? LatestVersion ?? "";
        }
    }

    /// <summary>The description's first line (the list shows two lines at most).</summary>
    public string ShortDescription => Description?.Split('\n').FirstOrDefault()?.Trim() ?? "";

    public string DownloadsText => TotalDownloads switch
    {
        null => "",
        >= 1_000_000_000 => $"{TotalDownloads / 1_000_000_000.0:0.#}B downloads",
        >= 1_000_000 => $"{TotalDownloads / 1_000_000.0:0.#}M downloads",
        >= 1_000 => $"{TotalDownloads / 1_000.0:0.#}K downloads",
        _ => $"{TotalDownloads} downloads"
    };

    partial void OnDescriptionChanged(string? value) => OnPropertyChanged(nameof(ShortDescription));
    partial void OnTotalDownloadsChanged(long? value) => OnPropertyChanged(nameof(DownloadsText));

    public static NuGetPackageRow Header(string text) => new(text) { IsHeader = true };

    public static NuGetPackageRow From(TransitivePackage package) => new(package.Id)
    {
        IsTransitive = true,
        InstalledVersion = package.Version,
        // One per line: some (Avalonia.BuildServices) come with ten packages.
        ReferencedByText = "Transitively referenced by:\n" + string.Join("\n", package.ReferencedBy)
    };

    public static NuGetPackageRow From(NuGetSearchResult result) => new(result.Id)
    {
        Authors = result.Authors,
        Description = result.Description,
        TotalDownloads = result.TotalDownloads,
        IsVerified = result.IsVerified,
        IconUrl = result.IconUrl,
        LatestVersion = result.Version
    };
}
