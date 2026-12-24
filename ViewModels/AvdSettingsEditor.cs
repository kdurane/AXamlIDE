using System;
using System.Collections.Generic;
using AXamlIDE.Services.Running;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AXamlIDE.ViewModels;

/// <summary>A size in the basic settings' drop-downs: "2 GB: most apps".</summary>
public sealed record SizeChoice(double Amount, string Name);

/// <summary>A choice in the Graphics drop-down.</summary>
public sealed record GraphicsChoice(EmulatorGraphics Value, string Name, string Hint);

/// <summary>
/// The common emulator settings as the New Emulator and Edit Settings windows edit them (name, memory, storage, cores,
/// graphics, keyboard, frame): <see cref="AvdSettings"/> with change notification.
/// </summary>
public sealed partial class AvdSettingsEditor : ObservableObject
{
    public AvdSettingsEditor(AvdSettings settings)
    {
        DisplayName = settings.DisplayName;
        RamMegabytes = settings.RamMegabytes;
        StorageGigabytes = settings.StorageGigabytes;
        CpuCores = settings.CpuCores;
        Graphics = Array.Find(GraphicsChoices, choice => choice.Value == settings.Graphics) ?? GraphicsChoices[0];
        HardwareKeyboard = settings.HardwareKeyboard;
        DeviceFrame = settings.DeviceFrame;
    }

    /// <summary>What a new emulator gets: a usable phone, drawn on the graphics card, typed into from the keyboard.</summary>
    public static AvdSettings NewDefaults(string name) => new(name, 2048, 6, Math.Clamp(Environment.ProcessorCount / 2, 2, 4),
        EmulatorGraphics.Automatic, HardwareKeyboard: true, DeviceFrame: true);

    public static GraphicsChoice[] GraphicsChoices { get; } =
    [
        new(EmulatorGraphics.Automatic, "Automatic", "The graphics card when it works, else software."),
        new(EmulatorGraphics.Hardware, "Hardware (graphics card)", "Fastest; try Software if the screen stays black or flickers."),
        new(EmulatorGraphics.Software, "Software", "Slower, but works without a usable graphics driver.")
    ];

    /// <summary>The processor cores the emulator may use: up to this machine's.</summary>
    public int MaxCpuCores { get; } = Math.Max(1, Environment.ProcessorCount);

    /// <summary>Memory in plain words, for the basic settings (exact megabytes are in the advanced ones).</summary>
    public static SizeChoice[] MemoryChoices { get; } =
    [
        new(1024, "1 GB: enough for simple apps"),
        new(2048, "2 GB: most apps (recommended)"),
        new(4096, "4 GB: large apps and games"),
        new(8192, "8 GB: very large apps")
    ];

    /// <summary>Space for apps in plain words, in gigabytes.</summary>
    public static SizeChoice[] StorageChoices { get; } =
    [
        new(2, "2 GB: a few small apps"),
        new(6, "6 GB: plenty for testing (recommended)"),
        new(16, "16 GB: big apps and lots of data"),
        new(32, "32 GB")
    ];

    /// <summary>The memory preset that matches, or null when a custom amount was set in the advanced settings.</summary>
    public SizeChoice? Memory
    {
        get => Array.Find(MemoryChoices, choice => (int)choice.Amount == RamMegabytes);
        set
        {
            if (value is not null)
                RamMegabytes = (int)value.Amount;
        }
    }

    public SizeChoice? Storage
    {
        get => Array.Find(StorageChoices, choice => Math.Abs(choice.Amount - StorageGigabytes) < 0.05);
        set
        {
            if (value is not null)
                StorageGigabytes = value.Amount;
        }
    }

    /// <summary>What the memory drop-down says when no preset matches.</summary>
    public string MemoryCustomText => $"{RamMegabytes / 1024.0:0.#} GB (set in Advanced settings)";

    public string StorageCustomText => $"{StorageGigabytes:0.#} GB (set in Advanced settings)";

    [ObservableProperty] public partial string DisplayName { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Memory), nameof(MemoryCustomText))]
    public partial int RamMegabytes { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Storage), nameof(StorageCustomText))]
    public partial double StorageGigabytes { get; set; }
    [ObservableProperty] public partial int CpuCores { get; set; }
    [ObservableProperty] public partial GraphicsChoice Graphics { get; set; }
    [ObservableProperty] public partial bool HardwareKeyboard { get; set; }
    [ObservableProperty] public partial bool DeviceFrame { get; set; }

    public AvdSettings ToSettings() => new(DisplayName.Trim(), Math.Max(512, RamMegabytes), Math.Max(1, StorageGigabytes),
        Math.Clamp(CpuCores, 1, MaxCpuCores), Graphics.Value, HardwareKeyboard, DeviceFrame);
}

/// <summary>A line of the full property list (Edit Settings): a config.ini key and its value.</summary>
public sealed partial class AvdPropertyRow(string key, string value) : ObservableObject
{
    public string Key { get; } = key;

    [ObservableProperty] public partial string Value { get; set; } = value;

    /// <summary>The value as it was loaded: only changed rows are written back.</summary>
    public string OriginalValue { get; } = value;

    /// <summary>What the key means, for the common ones; null otherwise.</summary>
    public string? Description => Descriptions.GetValueOrDefault(Key);

    private static readonly Dictionary<string, string> Descriptions = new(StringComparer.Ordinal)
    {
        ["hw.ramSize"] = "Memory (M or G)",
        ["vm.heapSize"] = "Memory each app may use",
        ["disk.dataPartition.size"] = "Internal storage",
        ["sdcard.size"] = "SD card size",
        ["hw.cpu.ncore"] = "Processor cores",
        ["hw.gpu.enabled"] = "Use a GPU (yes/no)",
        ["hw.gpu.mode"] = "auto, host, or swiftshader_indirect",
        ["hw.keyboard"] = "Computer keyboard types into it",
        ["hw.lcd.width"] = "Screen width in pixels",
        ["hw.lcd.height"] = "Screen height in pixels",
        ["hw.lcd.density"] = "Screen density (dpi)",
        ["hw.camera.back"] = "Back camera: emulated, webcam0, none",
        ["hw.camera.front"] = "Front camera: emulated, webcam0, none",
        ["hw.audioInput"] = "Microphone",
        ["hw.audioOutput"] = "Sound",
        ["hw.gps"] = "Location",
        ["hw.sensors.orientation"] = "Rotation sensor",
        ["hw.dPad"] = "Directional pad",
        ["hw.mainKeys"] = "Hardware back/home buttons",
        ["showDeviceFrame"] = "Draw the device's frame",
        ["fastboot.forceColdBoot"] = "Always do a full start",
        ["fastboot.forceFastBoot"] = "Quick boot from snapshot",
        ["PlayStore.enabled"] = "Google Play Store",
        ["avd.ini.displayname"] = "Name in lists",
        ["runtime.network.latency"] = "Network delay",
        ["runtime.network.speed"] = "Network speed"
    };
}
