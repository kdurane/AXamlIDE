using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AXamlIDE.Services.Running;

/// <summary>
/// Where the Android tools are: the SDK (for adb and the build) and a JDK (the Android build needs javac). Looked
/// for where Android Studio puts them, so an existing install is found rather than asked for.
/// </summary>
/// <param name="SdkDirectory">The Android SDK (has platform-tools/adb).</param>
/// <param name="JavaDirectory">A JDK (has bin/javac), or null to leave it to the .NET Android build to find one.</param>
public sealed record AndroidSdk(string SdkDirectory, string? JavaDirectory)
{
    public string AdbPath => Path.Combine(SdkDirectory, "platform-tools", OperatingSystem.IsWindows() ? "adb.exe" : "adb");

    /// <summary>The SDK's emulator (its "Android Emulator" package), or null when that package isn't installed.</summary>
    public string? EmulatorPath
    {
        get
        {
            var path = Path.Combine(SdkDirectory, "emulator", OperatingSystem.IsWindows() ? "emulator.exe" : "emulator");
            return File.Exists(path) ? path : null;
        }
    }

    /// <summary>The SDK and JDK on this machine, or null when there's no Android SDK.</summary>
    public static AndroidSdk? Find()
    {
        var sdk = SdkCandidates().FirstOrDefault(IsSdk);
        return sdk is null ? null : new AndroidSdk(sdk, FindJdk());
    }

    /// <summary>The JDK version the .NET Android build wants; others (a newer one Android Studio ships) fail it.</summary>
    private const int SupportedJavaVersion = 21;

    /// <summary>
    /// JAVA_HOME when it's set (the user's choice), else the installed JDK whose version the Android build supports:
    /// 21, then 17, then the first one found.
    /// </summary>
    private static string? FindJdk()
    {
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } javaHome && IsJdk(javaHome))
            return javaHome;

        var jdks = JdkCandidates().Where(IsJdk).Distinct().ToList();
        return jdks.FirstOrDefault(jdk => MajorVersion(jdk) == SupportedJavaVersion)
               ?? jdks.FirstOrDefault(jdk => MajorVersion(jdk) == 17)
               ?? jdks.FirstOrDefault();
    }

    /// <summary>The JDK's major version from its release file (<c>JAVA_VERSION="21.0.5"</c>), or null.</summary>
    internal static int? MajorVersion(string jdk)
    {
        var release = Path.Combine(jdk, "release");
        if (!File.Exists(release))
            return null;
        try
        {
            foreach (var line in File.ReadLines(release))
            {
                if (!line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal))
                    continue;
                var version = line["JAVA_VERSION=".Length..].Trim('"');
                var major = version.Split('.')[0];
                // Java 8 and older say "1.8.0".
                return int.TryParse(major, out var number) ? number : null;
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>The folders directly inside <paramref name="parent"/>, or none when it doesn't exist.</summary>
    private static IEnumerable<string> Subfolders(string parent)
    {
        try
        {
            return Directory.Exists(parent) ? Directory.GetDirectories(parent).Order(StringComparer.Ordinal) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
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

    /// <summary>
    /// The JDK Android Studio ships (jbr) wherever it's installed, then the system's JDKs (the folders package
    /// managers and installers put them in).
    /// </summary>
    private static IEnumerable<string> JdkCandidates()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            yield return Path.Combine(programFiles, "Android", "Android Studio", "jbr");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Android Studio", "jbr");
            foreach (var vendor in new[] { "Microsoft", "Eclipse Adoptium", "Java", "Zulu" })
                foreach (var jdk in Subfolders(Path.Combine(programFiles, vendor)))
                    yield return jdk;
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return "/Applications/Android Studio.app/Contents/jbr/Contents/Home";
            foreach (var jdk in Subfolders("/Library/Java/JavaVirtualMachines"))
                yield return Path.Combine(jdk, "Contents", "Home");
        }
        else
        {
            yield return Path.Combine(home, ".local", "share", "JetBrains", "Toolbox", "apps", "android-studio", "jbr");
            yield return "/opt/android-studio/jbr";
            yield return Path.Combine(home, "android-studio", "jbr");
            yield return "/snap/android-studio/current/jbr";
            foreach (var jdk in Subfolders("/usr/lib/jvm"))
                yield return jdk;
        }
    }
}
