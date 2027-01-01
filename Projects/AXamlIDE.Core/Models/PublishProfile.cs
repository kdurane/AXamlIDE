namespace AXamlIDE.Models;

/// <summary>What an Android publish makes: an APK (installed directly), an app bundle (for Google Play), or both.</summary>
public enum AndroidPackageKind
{
    Apk,
    Bundle,
    Both
}

/// <summary>
/// The Android part of a publish profile. The passwords are never part of it: a .pubxml usually gets committed.
/// </summary>
/// <param name="KeyStore">The keystore file, relative to the project folder or absolute.</param>
/// <param name="KeyAlias">Which key in it signs the app.</param>
public sealed record AndroidPackaging(AndroidPackageKind Kind, string KeyStore, string KeyAlias);

/// <summary>
/// One publish profile: a .pubxml in the project's Properties/PublishProfiles folder, so other IDEs and
/// <c>dotnet publish -p:PublishProfile=Name</c> all read the same file. Only the settings the Publish page shows are
/// here; PublishProfileStore keeps everything else in the file as it was.
/// </summary>
/// <param name="Name">The file name without .pubxml (what PublishProfile= takes).</param>
/// <param name="FilePath">The .pubxml file; it may not exist yet (a new profile).</param>
/// <param name="TargetId">Where it publishes to: <c>_TargetId</c> as profiles write it (Folder, ClickOnce, AzureWebApp...).</param>
/// <param name="PublishDir">The target location as written, relative to the project folder or absolute.</param>
/// <param name="TargetFramework">null = the project's (only) framework.</param>
/// <param name="RuntimeIdentifier">null = Portable (any runtime, framework-dependent).</param>
/// <param name="Android">Package and signing key, for an Android profile; null for the others.</param>
public sealed record PublishProfile(
    string Name,
    string FilePath,
    string TargetId,
    string PublishDir,
    string Configuration = "Release",
    string? TargetFramework = null,
    string? RuntimeIdentifier = null,
    bool SelfContained = false,
    bool DeleteExistingFiles = false,
    bool PublishSingleFile = false,
    bool PublishReadyToRun = false,
    bool PublishTrimmed = false,
    AndroidPackaging? Android = null)
{
    public bool IsPortable => RuntimeIdentifier is null;

    public override string ToString() => Name;
}
