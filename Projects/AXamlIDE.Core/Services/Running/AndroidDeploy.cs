using System;
using System.Collections.Generic;
using System.Linq;

namespace AXamlIDE.Services.Running;

/// <summary>
/// Deploying an Android app project to a device: the .NET Android build's Run target builds the APK, installs it on
/// the device adb is pointed at (AdbTarget) and starts it, as Start does for Android.
/// </summary>
public static class AndroidDeploy
{
    /// <summary>The SDK's error when the project needs a workload that isn't installed ("NETSDK1147: To build this
    /// project, the following workloads must be installed: android").</summary>
    public const string MissingWorkloadCode = "NETSDK1147";

    /// <summary>The project's Android target framework (net10.0-android), or null when it isn't an Android app.</summary>
    public static string? AndroidTargetFramework(IReadOnlyList<string> targetFrameworks)
        => targetFrameworks.FirstOrDefault(framework => framework.Contains("-android", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <c>dotnet build -t:Run</c> for the device, with the SDK found on this machine so the build doesn't need
    /// ANDROID_HOME set. The JDK goes in <see cref="EnvironmentVariables"/> instead.
    /// </summary>
    public static IReadOnlyList<string> CommandLine(string projectPath, string configuration, string targetFramework,
        string deviceSerial, AndroidSdk sdk)
    {
        List<string> arguments =
        [
            "build", projectPath,
            "-t:Run",
            "--configuration", configuration,
            "--framework", targetFramework,
            $"-p:AdbTarget=-s {deviceSerial}",
            $"-p:AndroidSdkDirectory={sdk.SdkDirectory}"
        ];
        return arguments;
    }

    /// <summary>
    /// The JDK found on this machine as JAVA_HOME, not as a <c>-p:JavaSdkDirectory</c>: a command-line property would
    /// override the one a project pins itself, and the Android build reads JAVA_HOME only when the project has none.
    /// </summary>
    public static IReadOnlyDictionary<string, string> EnvironmentVariables(AndroidSdk sdk)
        => sdk.JavaDirectory is { } java ? new Dictionary<string, string> { ["JAVA_HOME"] = java } : [];

    /// <summary>True when a build line is the missing-workload error, so the IDE can offer to install it.</summary>
    public static bool IsMissingWorkload(string buildLine)
        => buildLine.Contains(MissingWorkloadCode, StringComparison.Ordinal);

    /// <summary>
    /// Installing the workloads the project needs, as NETSDK1147 itself suggests: <c>dotnet workload restore</c> works
    /// out which (android, or android plus others for an older target framework). An SDK set up for user-local
    /// workloads (Linux distributions' packages are) installs them into ~/.dotnet, with no administrator rights.
    /// </summary>
    public static IReadOnlyList<string> InstallWorkloadCommandLine(string projectPath) => ["workload", "restore", projectPath];
}
