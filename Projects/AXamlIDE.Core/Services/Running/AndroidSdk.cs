using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AXamlIDE.Services.Running;

/// <summary>
/// Where the Android tools are: the SDK (for adb and the build) and a JDK (the Android build needs javac). Looked
/// for where Android Studio puts them, as Visual Studio and Rider find an existing install rather than asking.
/// </summary>
/// <param name="SdkDirectory">The Android SDK (has platform-tools/adb).</param>
/// <param name="JavaDirectory">A JDK (has bin/javac), or null to leave it to the .NET Android build to find one.</param>
public sealed record AndroidSdk(string SdkDirectory, string? JavaDirectory)
{
    public string AdbPath => Path.Combine(SdkDirectory, "platform-tools", OperatingSystem.IsWindows() ? "adb.exe" : "adb");

    /// <summary>The SDK and JDK on this machine, or null when there's no Android SDK.</summary>
    public static AndroidSdk? Find()
    {
        var sdk = SdkCandidates().FirstOrDefault(IsSdk);
        return sdk is null ? null : new AndroidSdk(sdk, JdkCandidates().FirstOrDefault(IsJdk));
    }

    private static bool IsSdk(string directory)
        => File.Exists(Path.Combine(directory, "platform-tools", OperatingSystem.IsWindows() ? "adb.exe" : "adb"));

    private static bool IsJdk(string directory)
        => File.Exists(Path.Combine(directory, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac"));

    /// <summary>ANDROID_HOME first (what the Android tools themselves read), then Android Studio's default folders.</summary>
    private static IEnumerable<string> SdkCandidates()
    {
        foreach (var variable in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value)
                yield return value;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Android", "android-sdk");
        }
        else if (OperatingSystem.IsMacOS())
            yield return Path.Combine(home, "Library", "Android", "sdk");
        else
            yield return Path.Combine(home, "Android", "Sdk");
    }

    /// <summary>JAVA_HOME, then the JDK Android Studio ships (jbr) wherever it's installed.</summary>
    private static IEnumerable<string> JdkCandidates()
    {
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } javaHome)
            yield return javaHome;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Android", "Android Studio", "jbr");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Android Studio", "jbr");
        }
        else if (OperatingSystem.IsMacOS())
            yield return "/Applications/Android Studio.app/Contents/jbr/Contents/Home";
        else
        {
            yield return Path.Combine(home, ".local", "share", "JetBrains", "Toolbox", "apps", "android-studio", "jbr");
            yield return "/opt/android-studio/jbr";
            yield return Path.Combine(home, "android-studio", "jbr");
            yield return "/snap/android-studio/current/jbr";
        }
    }
}
