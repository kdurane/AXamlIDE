using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace AXamlIDE.Services.Running;

/// <summary>
/// Works round an Avalonia build quirk. Its XAML compiler runs only when the C# compiler did
/// (<c>TargetsTriggeredByCompilation</c>), and rewrites obj's assembly in place. When the XAML fails to compile, the
/// C#-only assembly stays in obj, newer than every source; so the next build skips both compilers, reports no
/// errors, and copies an assembly with no compiled XAML to bin. The app (and the preview) then dies at startup
/// with "No precompiled XAML found for App". Deleting obj's assembly after such a failure makes the next build
/// compile again, so it reports the XAML error again until it's fixed.
/// </summary>
public static class AvaloniaXamlBuildRepair
{
    /// <summary>Avalonia's XAML compiler errors (AVLN2000 and so on).</summary>
    public static bool IsXamlCompileError(BuildDiagnostic diagnostic)
        => diagnostic.IsError && diagnostic.Code.StartsWith("AVLN", StringComparison.OrdinalIgnoreCase);

    /// <summary>The project a diagnostic names, without a multi-target build's "::TargetFramework=..." suffix.</summary>
    public static string? ProjectOf(BuildDiagnostic diagnostic)
    {
        if (diagnostic.Project is not { Length: > 0 } project)
            return null;
        var end = project.IndexOf("::", StringComparison.Ordinal);
        return end < 0 ? project : project[..end];
    }

    /// <summary>
    /// Deletes the assemblies this build compiled into the project's obj folders that its XAML compiler then failed
    /// on. Avalonia writes <c>obj/.../Avalonia/references</c> just before compiling XAML, so each one written since
    /// <paramref name="buildStartedUtc"/> marks an output folder; the assemblies in it written since then are the
    /// C#-only ones. Returns what was deleted.
    /// </summary>
    public static IReadOnlyList<string> ForgetUncompiledAssemblies(string projectPath, DateTime buildStartedUtc)
    {
        var deleted = new List<string>();
        var obj = Path.Combine(Path.GetDirectoryName(projectPath) ?? "", "obj");
        if (!Directory.Exists(obj))
            return deleted;

        try
        {
            foreach (var marker in Directory.EnumerateFiles(obj, "references", SearchOption.AllDirectories))
            {
                var avalonia = Path.GetDirectoryName(marker);
                if (!string.Equals(Path.GetFileName(avalonia), "Avalonia", StringComparison.Ordinal)
                    || File.GetLastWriteTimeUtc(marker) < buildStartedUtc
                    || Path.GetDirectoryName(avalonia) is not { } output)
                    continue;
                foreach (var assembly in Directory.EnumerateFiles(output, "*.dll"))
                {
                    if (File.GetLastWriteTimeUtc(assembly) < buildStartedUtc)
                        continue;
                    File.Delete(assembly);
                    deleted.Add(assembly);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Couldn't remove the uncompiled XAML assembly of {projectPath}: {ex.Message}");
        }
        return deleted;
    }
}
