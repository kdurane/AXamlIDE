using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AXamlIDE.Services.Workspace;

/// <summary>
/// A solution filter (.slnf): the solution with only some of its projects, which <c>dotnet build</c> takes in place of
/// the .sln. Building a solution with unloaded projects builds this, so they're skipped (a loaded
/// project that references one still builds it, as MSBuild follows references).
/// </summary>
public static class SolutionFilter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>The filter's JSON: <paramref name="projects"/> (full paths) listed relative to the solution's folder.</summary>
    public static string Create(string solutionPath, IEnumerable<string> projects)
    {
        var solutionFolder = Path.GetDirectoryName(Path.GetFullPath(solutionPath))!;
        var filter = new
        {
            solution = new
            {
                path = Path.GetFullPath(solutionPath),
                projects = projects.Select(project => Path.GetRelativePath(solutionFolder, project)).ToArray()
            }
        };
        return JsonSerializer.Serialize(filter, JsonOptions);
    }

    /// <summary>Write the filter to <paramref name="filterPath"/> (its folder made if needed) and return that path.</summary>
    public static string Write(string filterPath, string solutionPath, IEnumerable<string> projects)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filterPath)!);
        File.WriteAllText(filterPath, Create(solutionPath, projects));
        return filterPath;
    }
}
