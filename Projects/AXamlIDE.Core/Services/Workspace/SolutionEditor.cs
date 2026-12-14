using System;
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
    public static async Task<string?> RemoveProjectAsync(string solutionPath, string projectPath, CancellationToken ct = default)
    {
        var output = new StringBuilder();
        try
        {
            var exitCode = await DotNetProcess.RunAsync(Path.GetDirectoryName(solutionPath)!,
                ["sln", solutionPath, "remove", projectPath], line => output.AppendLine(line), ct);
            return exitCode == 0 ? null : output.ToString().Trim();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception)
        {
            return ex.Message;
        }
    }
}
