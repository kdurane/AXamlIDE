using System.Collections.Generic;
using System.IO;
using System.Linq;
using AXamlIDE.Models;
using AXamlIDE.Services.Running;

namespace AXamlIDE.Tests;

public sealed class AndroidSdkToolsTests
{
    [Fact]
    public void Parses_system_images_installed_and_available()
    {
        var images = AndroidSdkTools.ParseSystemImages("""
            Warning: This version only understands SDK XML versions up to 3 but an SDK XML file of version 4 was encountered.
            Installed packages:
              Path                                        | Version | Description                                | Location
              -------                                     | ------- | -------                                    | -------
              emulator                                    | 37.1.11 | Android Emulator                           | emulator
              system-images;android-36;google_apis;x86_64 | 7       | Google APIs Intel x86_64 Atom System Image | system-images/android-36/google_apis/x86_64

            Available Packages:
              Path                                                                            | Version           | Description
              -------                                                                         | -------           | -------
              system-images;android-34-ext10;google_apis_playstore;x86_64                     | 2                 | Google Play Intel x86_64 Atom System Image
              system-images;android-36;google_apis;x86_64                                     | 7                 | Google APIs Intel x86_64 Atom System Image
              system-images;android-34;android-tv;x86                                         | 3                 | Android TV Intel x86 Atom System Image

            Available Updates:
              system-images;android-36;google_apis;x86_64 | 7 | 8
            """);

        Assert.Equal(3, images.Count);
        var installed = Assert.Single(images, image => image.IsInstalled);
        Assert.Equal("system-images;android-36;google_apis;x86_64", installed.Package);
        Assert.Equal("Android 16 (API 36) · Google APIs · x86_64", installed.DisplayName);

        var extension = images.Single(image => image.Platform == "android-34-ext10");
        Assert.Equal("34", extension.ApiLevel);
        Assert.True(extension.IsExtension);
        Assert.Equal("Android 14 (API 34, extension 10) · Google Play · x86_64", extension.DisplayName);
        Assert.Equal("Android TV", images.Single(image => image.Tag == "android-tv").Kind);
    }

    [Fact]
    public void Parses_device_profiles()
    {
        var profiles = AndroidSdkTools.ParseDeviceProfiles("""
            Available devices definitions:
            id: 12 or "medium_phone"
                Name: Medium Phone
                OEM : Generic
            ---------
            id: 30 or "wearos_small_round"
                Name: Wear OS Small Round
                OEM : Google
                Tag : android-wear
            """);

        Assert.Equal(
        [
            new AndroidDeviceProfile("medium_phone", "Medium Phone", "Generic", null),
            new AndroidDeviceProfile("wearos_small_round", "Wear OS Small Round", "Google", "android-wear")
        ], profiles);
        Assert.Equal("Wear OS", profiles[1].Kind);
    }

    [Fact]
    public void Profiles_only_fit_their_kind_of_image()
    {
        var phone = new AndroidDeviceProfile("p", "Phone", "G", null);
        var tv = new AndroidDeviceProfile("t", "TV", "G", "android-tv");
        var phoneImage = new AndroidSystemImage("system-images;android-36;google_apis;x86_64", "android-36", "google_apis", "x86_64", "", false);
        var tvImage = new AndroidSystemImage("system-images;android-34;google-tv;x86", "android-34", "google-tv", "x86", "", false);

        Assert.True(phone.Fits(phoneImage));
        Assert.False(phone.Fits(tvImage));
        Assert.True(tv.Fits(tvImage));
        Assert.False(tv.Fits(phoneImage));
    }

    [Fact]
    public void Reads_download_progress()
    {
        Assert.Equal(new SdkProgress("Downloading x86_64-36_r07.zip...", 25),
            AndroidSdkTools.ParseProgress("[=========                              ] 25% Downloading x86_64-36_r07.zip..."));
        Assert.Null(AndroidSdkTools.ParseProgress("Installing system image"));
    }

    [Fact]
    public void Finds_the_licence_being_asked_about()
    {
        var text = AndroidSdkTools.LicenceText(new List<string>
        {
            "Downloading...",
            "License android-sdk-preview-license:",
            "---------------------------------------",
            "Terms and conditions.",
            "",
            "More terms.",
            "---------------------------------------"
        });
        Assert.Equal("License android-sdk-preview-license:\nTerms and conditions.\n\nMore terms.", text.Replace("\r\n", "\n"));
    }

    [Fact]
    public void Config_file_keeps_order_and_appends_new_keys()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllLines(Path.Combine(folder, "config.ini"), ["# comment", "hw.ramSize = 2G", "hw.keyboard=no", "hw.gpu.enabled=no", "hw.gpu.mode=auto"]);

        var config = AvdConfigFile.Load(folder);
        var settings = AvdSettings.Read(config, "Kiosk");
        Assert.Equal(new AvdSettings("Kiosk", 2048, 6, 4, EmulatorGraphics.Software, false, true), settings);

        (settings with { RamMegabytes = 3072, Graphics = EmulatorGraphics.Automatic, HardwareKeyboard = true }).Apply(config);
        config.Save();

        var lines = File.ReadAllLines(Path.Combine(folder, "config.ini"));
        Assert.Equal("# comment", lines[0]);
        Assert.Equal("hw.ramSize=3072M", lines[1]);
        Assert.Equal("hw.keyboard=yes", lines[2]);
        Assert.Equal("hw.gpu.enabled=yes", lines[3]);
        Assert.Contains("avd.ini.displayname=Kiosk", lines);
        Directory.Delete(folder, true);
    }

    [Fact]
    public void Reads_sizes_in_any_unit()
    {
        Assert.Equal(2048, AvdConfigFile.Megabytes("2G"));
        Assert.Equal(512, AvdConfigFile.Megabytes("512 MB"));
        Assert.Equal(1536, AvdConfigFile.Megabytes("1536"));
        Assert.Equal(6144, AvdConfigFile.Megabytes("6442450944", bareNumberIsBytes: true));
        Assert.Null(AvdConfigFile.Megabytes("lots"));
    }

    [Fact]
    public void Avd_names_keep_only_allowed_characters()
        => Assert.Equal("Pixel_7__API_36_", AndroidEmulator.ToAvdName(" Pixel 7 (API 36) "));
}
