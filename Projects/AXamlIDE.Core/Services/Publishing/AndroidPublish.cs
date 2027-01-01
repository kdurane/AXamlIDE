using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AXamlIDE.Models;
using AXamlIDE.Services.Running;

namespace AXamlIDE.Services.Publishing;

/// <summary>The keystore's password and the key's own (the same one unless the keystore is an old JKS file).</summary>
public sealed record AndroidKeyPasswords(string Store, string Key);

/// <summary>What the Publish dialog asks each time: the passwords, and the version to give the app (null = leave it).</summary>
public sealed record AndroidPublishInput(AndroidKeyPasswords Passwords, AndroidAppVersion? NewVersion);

/// <summary>
/// Publishing an Android app: <c>dotnet publish</c> with a profile that names the package format and the signing key.
/// The passwords go to the build in environment variables (the signing tools' "env:" form), so they're in no file,
/// command line or build output.
/// </summary>
public static class AndroidPublish
{
    private const string StorePassword = "AXAMLIDE_ANDROID_STORE_PASSWORD";
    private const string KeyPassword = "AXAMLIDE_ANDROID_KEY_PASSWORD";

    public static string Formats(AndroidPackageKind kind) => kind switch
    {
        AndroidPackageKind.Bundle => "aab",
        AndroidPackageKind.Both => "aab;apk",
        _ => "apk"
    };

    /// <summary>AndroidPackageFormat: the build makes an extra APK beside a bundle, but not the other way round.</summary>
    public static string MainFormat(AndroidPackageKind kind) => kind == AndroidPackageKind.Apk ? "apk" : "aab";

    public static AndroidPackageKind KindOf(string? formats)
    {
        var parts = (formats ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var bundle = parts.Contains("aab", StringComparer.OrdinalIgnoreCase);
        var apk = parts.Contains("apk", StringComparer.OrdinalIgnoreCase);
        return bundle ? apk ? AndroidPackageKind.Both : AndroidPackageKind.Bundle : AndroidPackageKind.Apk;
    }

    public static string DisplayName(AndroidPackageKind kind) => kind switch
    {
        AndroidPackageKind.Bundle => "App bundle (.aab)",
        AndroidPackageKind.Both => "APK and app bundle",
        _ => "APK (.apk)"
    };

    /// <summary>The keystore as a full path ("" when none is set); a relative one is under the project folder.</summary>
    public static string KeyStorePath(string projectPath, string keyStore)
        => keyStore.Trim().Length == 0 ? "" : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(projectPath)!, keyStore.Trim()));

    public static IReadOnlyList<string> Arguments(string projectPath, PublishProfile profile, AndroidSdk sdk) =>
    [
        .. PublishCommandLine.Arguments(projectPath, profile),
        $"-p:AndroidSdkDirectory={sdk.SdkDirectory}",
        $"-p:AndroidSigningStorePass=env:{StorePassword}",
        $"-p:AndroidSigningKeyPass=env:{KeyPassword}"
    ];

    public static IReadOnlyDictionary<string, string> Environment(AndroidSdk sdk, AndroidKeyPasswords passwords)
        => new Dictionary<string, string>(AndroidDeploy.EnvironmentVariables(sdk))
        {
            [StorePassword] = passwords.Store,
            [KeyPassword] = passwords.Key
        };

    /// <summary>The signed packages of this kind in the publish folder (the unsigned ones are left beside them).</summary>
    public static IReadOnlyList<string> SignedPackages(string folder, AndroidPackageKind kind)
        => !Directory.Exists(folder)
            ? []
            : [.. Formats(kind).Split(';').SelectMany(format => Directory.EnumerateFiles(folder, "*-Signed." + format)).Order(StringComparer.Ordinal)];
}
