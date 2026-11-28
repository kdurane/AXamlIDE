using System;
using AXamlIDE.Models;

namespace AXamlIDE.Services.Running;

/// <summary>
/// Which projects can be a startup project: the toolbar lists the ones that build an executable
/// (OutputType Exe or WinExe), like Visual Studio's startup project box, and Android apps.
/// </summary>
public static class StartupProjectFinder
{
    public static bool IsRunnable(string? outputType)
        => string.Equals(outputType, "Exe", StringComparison.OrdinalIgnoreCase)
           || string.Equals(outputType, "WinExe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// An executable, or an Android app: one with an Android target framework and a package name (ApplicationId).
    /// The package name is what tells it from an Android class library, since until the Android workload is
    /// installed MSBuild evaluates an app's OutputType as Library.
    /// </summary>
    public static bool IsRunnable(ProjectFacts facts)
        => IsRunnable(facts.OutputType)
           || facts.ApplicationId is not null && AndroidDeploy.AndroidTargetFramework(facts.TargetFrameworks) is not null;
}
