namespace AXamlIDE.Models;

/// <summary>
/// An emulator the SDK can start (an Android Virtual Device: a folder under ~/.android/avd made by Android Studio or
/// avdmanager), whether it's running or not.
/// </summary>
/// <param name="Name">The AVD's name ("Pixel_7_API_34"), what <c>emulator -avd</c> takes.</param>
/// <param name="DisplayName">What to call it ("Pixel 7 API 34").</param>
/// <param name="ApiLevel">The Android API level of its system image ("34"), or null when its files don't say.</param>
/// <param name="ImageKind">The system image's kind ("Google APIs", "Google Play"), or null.</param>
/// <param name="Abi">The image's CPU ("x86_64", "arm64-v8a"), or null.</param>
/// <param name="DeviceProfile">The hardware it copies ("Pixel 7", "10.1in WXGA (Tablet)"), or null.</param>
/// <param name="Screen">Its screen in pixels ("1080 × 2400"), or null.</param>
/// <param name="Folder">Its folder (disk images, snapshots, config.ini).</param>
public sealed record AndroidVirtualDevice(
    string Name,
    string DisplayName,
    string? ApiLevel,
    string? ImageKind,
    string? Abi,
    string? DeviceProfile,
    string? Screen,
    string Folder)
{
    /// <summary>One line about it: "API 36 · Google APIs · x86_64 · 1280 × 800".</summary>
    public string Summary
    {
        get
        {
            var parts = new System.Collections.Generic.List<string>();
            if (ApiLevel is not null)
                parts.Add($"API {ApiLevel}");
            if (ImageKind is not null)
                parts.Add(ImageKind);
            if (Abi is not null)
                parts.Add(Abi);
            if (Screen is not null)
                parts.Add(Screen);
            return string.Join(" · ", parts);
        }
    }
}
