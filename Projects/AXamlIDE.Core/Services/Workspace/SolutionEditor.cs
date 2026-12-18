using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Services.Testing;

namespace AXamlIDE.Services.Workspace;

/// <summary>Changes to a solution file, made with <c>dotnet sln</c> (so .sln and .slnx are both written as the SDK writes them).</summary>
public static class SolutionEditor
{
    /// <summary>Take a project out of the solution (its files stay). Null on success, else what went wrong.</summary>
    public static Task<string?> RemoveProjectAsync(string solutionPath, string projectPath, CancellationToken ct = default)
        => RunAsync(solutionPath, ["sln", solutionPath, "remove", projectPath], ct);

    /// <summary>Put existing projects in the solution (Add > Existing Project...). Null on success, else what went wrong.</summary>
    public static Task<string?> AddProjectsAsync(string solutionPath, IReadOnlyList<string> projectPaths, CancellationToken ct = default)
        => RunAsync(solutionPath, ["sln", solutionPath, "add", .. projectPaths], ct);

    /// <summary>
    /// Write the .slnx beside a .sln (<c>dotnet sln migrate</c>): the same projects, folders and configurations in
    /// the newer XML format. The .sln is left as it is. Null on success, else what went wrong.
    /// </summary>
    public static async Task<string?> MigrateToSlnxAsync(string solutionPath, CancellationToken ct = default)
    {
        var target = SlnxPathFor(solutionPath);
        if (File.Exists(target))
            return $"{Path.GetFileName(target)} already exists.";
        if (await RunAsync(solutionPath, ["sln", solutionPath, "migrate"], ct) is { } error)
            return error;
        return File.Exists(target) ? null : $"dotnet sln migrate didn't write {Path.GetFileName(target)}.";
    }

    /// <summary>Where <see cref="MigrateToSlnxAsync"/> writes: the same name, .slnx.</summary>
    public static string SlnxPathFor(string solutionPath) => Path.ChangeExtension(solutionPath, ".slnx");

    /// <summary>
    /// Files named after the solution that would be left behind when it's renamed: Rider's shared and per-user
    /// settings (X.sln.DotSettings, X.sln.DotSettings.user). Each existing one is renamed to follow the new
    /// solution, unless the new name is taken. Returns the files renamed (their new paths).
    /// </summary>
    public static IReadOnlyList<string> MoveCompanionFiles(string oldSolution, string newSolution)
    {
        var moved = new List<string>();
        foreach (var suffix in CompanionSuffixes)
        {
            var from = oldSolution + suffix;
            var to = newSolution + suffix;
            if (!File.Exists(from) || File.Exists(to))
                continue;
            try
            {
                File.Move(from, to);
                moved.Add(to);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left where it is: Rider makes a fresh one.
            }
        }
        return moved;
    }

    private static readonly string[] CompanionSuffixes = [".DotSettings", ".DotSettings.user"];

    private static async Task<string?> RunAsync(string solutionPath, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var output = new StringBuilder();
        try
        {
            var exitCode = await DotNetProcess.RunAsync(Path.GetDirectoryName(solutionPath)!, arguments, line => output.AppendLine(line), ct);
            return exitCode == 0 ? null : output.ToString().Trim();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception)
        {
            return ex.Message;
        }
    }
}
