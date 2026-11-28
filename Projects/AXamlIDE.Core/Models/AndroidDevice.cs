namespace AXamlIDE.Models;

/// <summary>
/// A phone or emulator adb can see (a line of <c>adb devices -l</c>), for the toolbar's device picker.
/// </summary>
/// <param name="Serial">adb's id for it ("R58M12ABC", "emulator-5554"), what <c>adb -s</c> takes.</param>
/// <param name="Model">The model adb reports ("Pixel 7"), or null when it doesn't say (unauthorized phones).</param>
/// <param name="State">adb's state: "device" when it's ready, else "unauthorized", "offline", "no permissions"...</param>
public sealed record AndroidDevice(string Serial, string? Model, string State)
{
    /// <summary>Connected and allowed: something can be installed on it.</summary>
    public bool IsReady => State == "device";

    public bool IsEmulator => Serial.StartsWith("emulator-", System.StringComparison.Ordinal);

    /// <summary>What the picker shows: "Pixel 7", "Emulator: sdk gphone64 x86 64", plus why it can't be used yet.</summary>
    public string DisplayName
    {
        get
        {
            var name = Model ?? Serial;
            if (IsEmulator)
                name = $"Emulator: {name}";
            return State switch
            {
                "device" => name,
                "unauthorized" => $"{name} (allow USB debugging on the phone)",
                "no permissions" => $"{name} (no permission: needs udev rules for adb)",
                _ => $"{name} ({State})"
            };
        }
    }

    /// <summary>The picker's tooltip: the serial too, to tell two of the same phone apart.</summary>
    public string Details => $"{DisplayName}, serial {Serial}";
}
