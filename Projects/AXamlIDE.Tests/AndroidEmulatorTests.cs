using System;
using System.Collections.Generic;
using System.IO;
using AXamlIDE.Models;
using AXamlIDE.Services.Running;

namespace AXamlIDE.Tests;

public sealed class AndroidEmulatorTests : IDisposable
{
    private readonly string _avdHome = Directory.CreateTempSubdirectory("axamlide-avd").FullName;

    public void Dispose() => Directory.Delete(_avdHome, recursive: true);

    private static AndroidVirtualDevice Avd(string name) => new(name, name.Replace('_', ' '), "36", null, null, null, null, "/avd/" + name);

    [Fact]
    public void Reads_an_avd_from_its_ini_and_config()
    {
        var folder = Path.Combine(_avdHome, "Kiosk_Tablet.avd");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(_avdHome, "Kiosk_Tablet.ini"), $"avd.ini.encoding=UTF-8\npath={folder}\npath.rel=avd/Kiosk_Tablet.avd\ntarget=android-36\n");
        File.WriteAllText(Path.Combine(folder, "config.ini"), """
            abi.type = x86_64
            hw.device.name = 10.1in WXGA (Tablet)
            hw.lcd.height = 800
            hw.lcd.width = 1280
            image.sysdir.1 = system-images/android-36/google_apis/x86_64/
            tag.display = Google APIs
            """);

        var avd = Assert.Single(AndroidEmulator.ListVirtualDevices(_avdHome));

        Assert.Equal(new AndroidVirtualDevice("Kiosk_Tablet", "Kiosk Tablet", "36", "Google APIs", "x86_64",
            "10.1in WXGA (Tablet)", "1280 × 800", folder), avd);
        Assert.Equal("API 36 · Google APIs · x86_64 · 1280 × 800", avd.Summary);
    }

    [Fact]
    public void Uses_the_display_name_and_skips_avds_whose_folder_is_gone()
    {
        var folder = Path.Combine(_avdHome, "Pixel_7.avd");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(_avdHome, "Pixel_7.ini"), "path=/nowhere/Pixel_7.avd\n");   // falls back to NAME.avd beside it
        File.WriteAllText(Path.Combine(folder, "config.ini"), "avd.ini.displayname=Pixel 7 API 34\nimage.sysdir.1=system-images/android-34/google_apis_playstore/x86_64/\n");
        File.WriteAllText(Path.Combine(_avdHome, "Deleted.ini"), "path=/nowhere/Deleted.avd\n");

        var avd = Assert.Single(AndroidEmulator.ListVirtualDevices(_avdHome));
        Assert.Equal("Pixel 7 API 34", avd.DisplayName);
        Assert.Equal("34", avd.ApiLevel);
    }

    [Fact]
    public void Missing_avd_folder_is_an_empty_list()
        => Assert.Empty(AndroidEmulator.ListVirtualDevices(Path.Combine(_avdHome, "missing")));

    [Fact]
    public void Merges_phones_running_emulators_and_stopped_avds()
    {
        var connected = new List<AndroidDevice>
        {
            new("emulator-5554", "sdk gphone64 x86 64", "device"),
            new("R58M12ABC", "SM G973F", "device")
        };
        var avds = new[] { Avd("Kiosk"), Avd("Phone"), Avd("Tablet") };
        var running = new Dictionary<string, string> { ["emulator-5554"] = "Phone", ["emulator-5556"] = "Tablet" };

        var devices = AndroidDeviceList.Merge(connected, avds, running, canStartEmulators: true);

        Assert.Equal(
        [
            new AndroidDevice("R58M12ABC", "SM G973F", "device"),
            new AndroidDevice("emulator-5554", "sdk gphone64 x86 64", "device", avds[1]),
            new AndroidDevice("emulator-5556", null, AndroidDevice.Starting, avds[2]),
            AndroidDevice.Stopped(avds[0])
        ], devices);
        Assert.Equal("Emulator: Phone", devices[1].DisplayName);
        Assert.Equal("Emulator: Tablet (starting)", devices[2].DisplayName);
        Assert.Equal("Emulator: Kiosk (not running)", devices[3].DisplayName);
    }

    [Fact]
    public void Stopped_avds_are_left_out_without_the_emulator_package()
        => Assert.Empty(AndroidDeviceList.Merge([], [Avd("Kiosk")], new Dictionary<string, string>(), canStartEmulators: false));

    [Fact]
    public void An_emulator_keeps_its_key_from_stopped_to_running()
    {
        var avd = Avd("Kiosk");
        Assert.Equal(AndroidDevice.Stopped(avd).Key, new AndroidDevice("emulator-5554", null, "device", avd).Key);
        Assert.Equal("R58M12ABC", new AndroidDevice("R58M12ABC", null, "device").Key);
    }

    [Fact]
    public void Api_level_comes_from_the_target_or_the_image_folder()
    {
        Assert.Equal("36", AndroidEmulator.ApiLevel("android-36", null));
        Assert.Equal("34", AndroidEmulator.ApiLevel(null, @"system-images\android-34\google_apis\x86_64\"));
        Assert.Null(AndroidEmulator.ApiLevel(null, null));
    }
}
