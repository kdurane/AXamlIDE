namespace AXamlIDE.Models;

/// <summary>
/// Something the toolbar's device picker offers: a phone or emulator adb can see (a line of <c>adb devices -l</c>), or
/// an emulator that isn't running yet, which Run starts first.
/// </summary>
/// <param name="Serial">adb's id for it ("R58M12ABC", "emulator-5554"), what <c>adb -s</c> takes; empty while it isn't running.</param>
/// <param name="Model">The model adb reports ("Pixel 7"), or null when it doesn't say (unauthorized phones).</param>
/// <param name="State">adb's state: "device" when it's ready, else "unauthorized", "offline", "no permissions"...; <see cref="NotRunning"/> for an emulator that isn't started.</param>
/// <param name="VirtualDevice">The emulator's AVD (name, API level...), or null for a phone, or an emulator whose AVD isn't known.</param>
public sealed record AndroidDevice(string Serial, string? Model, string State, AndroidVirtualDevice? VirtualDevice = null)
{
    /// <summary>The <see cref="State"/> of an emulator that isn't running.</summary>
    public const string NotRunning = "not running";

    /// <summary>The <see cref="State"/> of an emulator that has started but adb doesn't list yet.</summary>
    public const string Starting = "starting";

    /// <summary>An emulator that isn't running: picking it and pressing Run starts it.</summary>
    public static AndroidDevice Stopped(AndroidVirtualDevice virtualDevice) => new("", null, NotRunning, virtualDevice);

    /// <summary>Connected and allowed: something can be installed on it.</summary>
    public bool IsReady => State == "device";

    /// <summary>An emulator that isn't running (yet): Run starts it, then deploys.</summary>
    public bool IsStopped => State == NotRunning;

    public bool IsEmulator => VirtualDevice is not null || Serial.StartsWith("emulator-", System.StringComparison.Ordinal);

    /// <summary>
    /// What stays the same for the same device: its serial, but for an emulator its AVD, so the picker keeps it chosen
    /// while it starts (it gets a serial then).
    /// </summary>
    public string Key => VirtualDevice is { } avd ? $"avd:{avd.Name}" : Serial;

    /// <summary>What the picker shows: "Pixel 7", "Emulator: Pixel 7 API 34", plus why it can't be used yet.</summary>
    public string DisplayName
    {
        get
        {
            var name = VirtualDevice?.DisplayName ?? Model ?? Serial;
            if (IsEmulator)
                name = $"Emulator: {name}";
            return State switch
            {
                "device" => name,
                NotRunning => $"{name} (not running)",
                "unauthorized" => $"{name} (allow USB debugging on the phone)",
                "no permissions" => $"{name} (no permission: needs udev rules for adb)",
                _ => $"{name} ({State})"
            };
        }
    }

    /// <summary>The picker's tooltip: the serial too, to tell two of the same phone apart.</summary>
    public string Details => IsStopped
        ? $"{DisplayName}: Run starts it, then deploys. {VirtualDevice?.Summary}"
        : VirtualDevice is { } avd
            ? $"{DisplayName}, serial {Serial}. {avd.Summary}"
            : $"{DisplayName}, serial {Serial}";
}
