using System.IO;
using AXamlIDE.Models;
using AXamlIDE.Services.Running;

namespace AXamlIDE.Tests;

public sealed class AndroidDeployTests
{
    [Fact]
    public void Parses_adb_devices_with_models_and_states()
    {
        var devices = Adb.ParseDevices("""
            * daemon not running; starting now at tcp:5037
            * daemon started successfully
            List of devices attached
            R58M12ABC              device usb:1-2 product:beyond1 model:SM_G973F device:beyond1 transport_id:3
            emulator-5554          device product:sdk_gphone64_x86_64 model:sdk_gphone64_x86_64 device:emu64xa transport_id:1
            0A1B2C3D               unauthorized usb:1-1 transport_id:4
            0123456789             no permissions (missing udev rules? user is in the plugdev group); see [http://developer.android.com/tools/device.html]

            """);

        Assert.Equal(
        [
            new AndroidDevice("R58M12ABC", "SM G973F", "device"),
            new AndroidDevice("emulator-5554", "sdk gphone64 x86 64", "device"),
            new AndroidDevice("0A1B2C3D", null, "unauthorized"),
            new AndroidDevice("0123456789", null, "no permissions")
        ], devices);
    }

    [Fact]
    public void No_devices_is_an_empty_list()
        => Assert.Empty(Adb.ParseDevices("List of devices attached\n\n"));

    [Fact]
    public void Device_names_say_why_they_cant_be_used()
    {
        Assert.Equal("Pixel 7", new AndroidDevice("abc", "Pixel 7", "device").DisplayName);
        Assert.Equal("Emulator: sdk gphone64", new AndroidDevice("emulator-5554", "sdk gphone64", "device").DisplayName);
        Assert.Equal("abc (allow USB debugging on the phone)", new AndroidDevice("abc", null, "unauthorized").DisplayName);
        Assert.False(new AndroidDevice("abc", null, "offline").IsReady);
    }

    [Fact]
    public void Finds_the_android_target_framework()
    {
        Assert.Equal("net10.0-android", AndroidDeploy.AndroidTargetFramework(["net10.0-ios", "net10.0-android"]));
        Assert.Null(AndroidDeploy.AndroidTargetFramework(["net10.0"]));
    }

    [Fact]
    public void Deploys_with_the_run_target_to_the_chosen_device()
    {
        var arguments = AndroidDeploy.CommandLine("/src/App.Android/App.Android.csproj", "Debug", "net10.0-android",
            "R58M12ABC", new AndroidSdk("/home/me/Android/Sdk", "/opt/jdk"));

        Assert.Equal(
        [
            "build", "/src/App.Android/App.Android.csproj", "-t:Run", "--configuration", "Debug",
            "--framework", "net10.0-android", "-p:AdbTarget=-s R58M12ABC",
            "-p:AndroidSdkDirectory=/home/me/Android/Sdk"
        ], arguments);
    }

    [Fact]
    public void Passes_the_jdk_as_java_home_so_a_project_pin_wins()
    {
        Assert.Equal("/opt/jdk", AndroidDeploy.EnvironmentVariables(new AndroidSdk("/sdk", "/opt/jdk"))["JAVA_HOME"]);
        Assert.Empty(AndroidDeploy.EnvironmentVariables(new AndroidSdk("/sdk", null)));
    }

    [Fact]
    public void Reads_the_jdk_major_version_from_its_release_file()
    {
        var jdk = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Combine(jdk, "release"), "IMPLEMENTOR=\"Eclipse Adoptium\"\nJAVA_VERSION=\"21.0.13\"\n");
            Assert.Equal(21, AndroidSdk.MajorVersion(jdk));
            File.WriteAllText(Path.Combine(jdk, "release"), "JAVA_VERSION=\"1.8.0_402\"\n");
            Assert.Equal(1, AndroidSdk.MajorVersion(jdk));
            File.Delete(Path.Combine(jdk, "release"));
            Assert.Null(AndroidSdk.MajorVersion(jdk));
        }
        finally
        {
            Directory.Delete(jdk, recursive: true);
        }
    }

    [Fact]
    public void An_android_app_is_a_startup_project_even_before_the_workload_is_installed()
    {
        // Without the workload, MSBuild evaluates the app's OutputType as Library.
        Assert.True(StartupProjectFinder.IsRunnable(new ProjectFacts("App.Android", "Library", null, null, [], ["net10.0-android"], "com.example.app")));
        Assert.False(StartupProjectFinder.IsRunnable(new ProjectFacts("Lib", "Library", null, null, [], ["net10.0-android"])));
        Assert.True(StartupProjectFinder.IsRunnable(new ProjectFacts("App", "WinExe", null, null, [], ["net10.0"])));
    }

    [Fact]
    public void Recognises_the_missing_workload_error()
    {
        Assert.True(AndroidDeploy.IsMissingWorkload(
            "/usr/lib64/dotnet/sdk/11.0.100/Sdks/Microsoft.NET.Sdk/targets/Microsoft.NET.Sdk.ImportWorkloads.targets(38,5): error NETSDK1147: To build this project, the following workloads must be installed: android"));
        Assert.False(AndroidDeploy.IsMissingWorkload("Build succeeded."));
    }
}
