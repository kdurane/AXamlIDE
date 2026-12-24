using System.Collections.Generic;

namespace AXamlIDE.Models;

/// <summary>
/// An Android system image an emulator runs (an SDK package such as "system-images;android-36;google_apis;x86_64"),
/// installed or downloadable.
/// </summary>
/// <param name="Package">The SDK package path, what sdkmanager and avdmanager take.</param>
/// <param name="Platform">The platform part ("android-36", "android-34-ext10", "android-Baklava").</param>
/// <param name="Tag">The image's kind ("google_apis", "google_apis_playstore", "default", "android-tv"...).</param>
/// <param name="Abi">Its CPU ("x86_64", "arm64-v8a").</param>
/// <param name="Description">sdkmanager's description ("Google APIs Intel x86_64 Atom System Image").</param>
/// <param name="IsInstalled">It's downloaded already.</param>
public sealed record AndroidSystemImage(string Package, string Platform, string Tag, string Abi, string Description, bool IsInstalled)
{
    /// <summary>The API level ("36"; "34" for "android-34-ext10"), or the platform's own name for previews.</summary>
    public string ApiLevel
    {
        get
        {
            var level = Platform.StartsWith("android-", System.StringComparison.Ordinal) ? Platform["android-".Length..] : Platform;
            var dash = level.IndexOf('-');
            return dash > 0 ? level[..dash] : level;
        }
    }

    /// <summary>The API level as a number for sorting (0 for previews named by letter).</summary>
    public double ApiNumber => double.TryParse(ApiLevel, System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 0;

    /// <summary>An SDK extension image ("android-34-ext10"): the same Android with newer extension libraries.</summary>
    public bool IsExtension => Platform.Contains("-ext", System.StringComparison.Ordinal);

    /// <summary>"Android 16" for API 36, or null when the level isn't one we know.</summary>
    public string? AndroidVersion => AndroidVersions.GetValueOrDefault(ApiLevel) is { } version ? $"Android {version}" : null;

    /// <summary>What kind of image, in words: "Google Play", "Google APIs", "No Google apps"...</summary>
    public string Kind => Tag switch
    {
        "google_apis" => "Google APIs",
        "google_apis_playstore" => "Google Play",
        "default" => "No Google apps",
        "aosp_atd" => "Automated tests (no Google apps)",
        "google_atd" => "Automated tests (Google APIs)",
        "android-tv" => "Android TV",
        "google-tv" => "Google TV",
        "android-wear" => "Wear OS",
        "android-desktop" => "Desktop",
        _ when Tag.StartsWith("android-automotive", System.StringComparison.Ordinal) => "Automotive",
        _ when Tag.Contains("xr", System.StringComparison.Ordinal) => "XR",
        _ => Description
    };

    /// <summary>For phones and tablets (not TV, Wear OS, cars, desktop or XR).</summary>
    public bool IsPhoneOrTablet => Tag is "google_apis" or "google_apis_playstore" or "default" or "aosp_atd" or "google_atd";

    /// <summary>The list's line: "Android 16 (API 36) · Google APIs · x86_64".</summary>
    public string DisplayName
    {
        get
        {
            var level = IsExtension ? $"API {ApiLevel}, extension {Platform[(Platform.IndexOf("-ext", System.StringComparison.Ordinal) + 4)..]}" : $"API {ApiLevel}";
            var version = AndroidVersion is { } android ? $"{android} ({level})" : level;
            return $"{version} · {Kind} · {Abi}";
        }
    }

    /// <summary>Where it's installed, relative to the SDK folder ("system-images/android-36/google_apis/x86_64").</summary>
    public string RelativeFolder => Package.Replace(';', '/');

    private static readonly Dictionary<string, string> AndroidVersions = new()
    {
        ["21"] = "5.0", ["22"] = "5.1", ["23"] = "6.0", ["24"] = "7.0", ["25"] = "7.1", ["26"] = "8.0", ["27"] = "8.1",
        ["28"] = "9", ["29"] = "10", ["30"] = "11", ["31"] = "12", ["32"] = "12L", ["33"] = "13", ["34"] = "14",
        ["35"] = "15", ["36"] = "16"
    };
}

/// <summary>
/// The hardware an emulator copies (screen size, density, buttons): one of avdmanager's device definitions.
/// </summary>
/// <param name="Id">avdmanager's id ("pixel_7", "medium_phone").</param>
/// <param name="Name">Its name ("Pixel 7").</param>
/// <param name="Oem">Who makes it ("Google", "Generic").</param>
/// <param name="Tag">What it is when it isn't a phone or tablet ("android-tv", "android-wear"...), else null.</param>
public sealed record AndroidDeviceProfile(string Id, string Name, string Oem, string? Tag)
{
    /// <summary>"Phone or tablet", "TV", "Wear OS", "Automotive", "Desktop".</summary>
    public string Kind => Tag switch
    {
        null => "Phone or tablet",
        "android-tv" or "google-tv" => "TV",
        "android-wear" => "Wear OS",
        "android-desktop" => "Desktop",
        _ when Tag.StartsWith("android-automotive", System.StringComparison.Ordinal) => "Automotive",
        _ => Tag
    };

    public bool IsPhoneOrTablet => Tag is null;

    /// <summary>The list's line: "Pixel 7 (Google)".</summary>
    public string DisplayName => $"{Name} ({Oem})";

    /// <summary>Whether a system image fits this hardware: TV images on TVs, phone images on phones and tablets...</summary>
    public bool Fits(AndroidSystemImage image) => IsPhoneOrTablet
        ? image.IsPhoneOrTablet
        : Kind == "TV" ? image.Kind is "Android TV" or "Google TV"
        : image.Kind == Kind;
}
