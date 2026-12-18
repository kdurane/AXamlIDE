using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Models;

namespace AXamlIDE.Services.Lsp;

/// <summary>What the IDE currently has open: a root folder, and the .sln if one was opened.</summary>
/// <param name="Projects">For a plain folder, the project files the workspace found under it (WorkspaceModel), so
/// a server given projects rather than a solution loads the same ones the rest of the IDE knows about.</param>
/// <summary>
/// What the language servers load. <paramref name="SearchForSolution"/>: with no <paramref name="SolutionPath"/>, use a
/// solution found in the folder if there is one (a plain folder); false when a project was opened on its own, so
/// only <paramref name="Projects"/> are loaded.
/// </summary>
public sealed record LspWorkspace(string RootPath, string? SolutionPath, IReadOnlyList<string>? Projects = null, bool SearchForSolution = true);

/// <summary>How to find, launch and prepare one language server. Add a new server by adding one of these.</summary>
/// <param name="Id">Shown in the status bar; also the log prefix.</param>
/// <param name="LanguageIds">The OpenDocument.LanguageId values this server handles. One server per language:
/// if two configs claim the same language, the later one in the list wins.</param>
/// <param name="ResolveCommand">Full path to the executable, or null if it isn't installed.</param>
/// <param name="InstallHint">Shown when ResolveCommand returns null.</param>
/// <param name="BuildArgs">Command-line arguments, which may depend on the workspace.</param>
/// <param name="AfterInitialize">Runs once the initialize handshake is done - for servers that need
/// a custom notification before they do anything (Roslyn's solution/open).</param>
/// <param name="WaitsForProjectInitialization">The status reads "loading solution..." until the server
/// sends workspace/projectInitializationComplete.</param>
/// <param name="Settings">Answers the server's workspace/configuration questions, by section name; null (or no
/// function) leaves the server's default.</param>
/// <param name="Environment">Extra environment variables for the server's process.</param>
public sealed record LspServerConfig(
    string Id,
    IReadOnlyList<string> LanguageIds,
    Func<string?> ResolveCommand,
    string InstallHint,
    Func<LspWorkspace, IReadOnlyList<string>>? BuildArgs = null,
    Func<LspClient, LspWorkspace, Task>? AfterInitialize = null,
    bool WaitsForProjectInitialization = false,
    Func<string, object?>? Settings = null,
    IReadOnlyDictionary<string, string>? Environment = null);

public static class LspServers
{
    /// <summary>The language servers enabled by default.</summary>
    /// <param name="features">The user's current editor settings: some are Roslyn options (inlay hints...).</param>
    /// <param name="codeAnalysisRunning">Run Code Analysis on Solution is collecting its pass (RoslynSettings).</param>
    public static IReadOnlyList<LspServerConfig> Defaults(Func<EditorFeatureSettings> features, Func<bool>? codeAnalysisRunning = null)
        => [Roslyn with { Settings = section => RoslynSettings.Get(section, features(), codeAnalysisRunning?.Invoke() ?? false) }];

    // AXSG is temporarily disabled while the in-process completion engine is evaluated.
    private static LspServerConfig Axaml { get; } = new(
        Id: "axsg-lsp",
        LanguageIds: [LanguageIds.Axaml],
        ResolveCommand: () => FindTool("axsg-lsp", "AXAMLIDE_LSP"),
        InstallHint: "expected in ~/.dotnet/tools, or set AXAMLIDE_LSP");

    /// <summary>
    /// Microsoft's Roslyn language server (the engine behind the C# extensions of other editors).
    ///   dotnet tool install -g roslyn-language-server --prerelease
    /// Check `roslyn-language-server --help`: if it exits straight away complaining about a required
    /// option (e.g. --extensionLogDirectory), add it to the arguments below. The reason shows in the
    /// status bar.
    /// </summary>
    private static LspServerConfig Roslyn { get; } = new(
        Id: "roslyn",
        LanguageIds: [LanguageIds.CSharp],
        ResolveCommand: () => FindTool("roslyn-language-server", "AXAMLIDE_ROSLYN"),
        InstallHint: "dotnet tool install -g roslyn-language-server --prerelease, or set AXAMLIDE_ROSLYN",
        BuildArgs: _ => ["--stdio", "--logLevel", "Information", "--telemetryLevel", "off"],
        AfterInitialize: OpenRoslynWorkspace,
        WaitsForProjectInitialization: true,
        // The server is built for .NET 10 but loads the SDK's source generators, which are built for the SDK's own
        // runtime: the .NET 11 SDK's regex and JSON generators need System.Collections.Immutable 11 and fail to
        // load, without a word, on .NET 10 ([GeneratedRegex] methods then show CS8795). On the newest installed
        // runtime they load; with only .NET 10 installed this changes nothing.
        Environment: new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD"] = "LatestMajor" });

    /// <summary>
    /// Community alternative that pushes diagnostics and needs no extra handshake:
    ///   dotnet tool install -g csharp-ls
    /// Check `csharp-ls --help` for the exact solution option on the version you install.
    /// </summary>
    public static LspServerConfig CSharpLs { get; } = new(
        Id: "csharp-ls",
        LanguageIds: [LanguageIds.CSharp],
        ResolveCommand: () => FindTool("csharp-ls", "AXAMLIDE_CSHARP_LS"),
        InstallHint: "dotnet tool install -g csharp-ls, or set AXAMLIDE_CSHARP_LS",
        BuildArgs: ws => ws.SolutionPath is { } sln
            ? new[] { "--solution", sln }
            : Array.Empty<string>());

    // Roslyn does nothing useful until it is told what to load.
    private static Task OpenRoslynWorkspace(LspClient client, LspWorkspace workspace)
    {
        var solution = workspace.SolutionPath ?? (workspace.SearchForSolution ? FindSolution(workspace.RootPath) : null);
        if (solution is not null)
        {
            client.Notify("solution/open", new { solution = new Uri(solution).AbsoluteUri });
            return Task.CompletedTask;
        }

        // Plain folder with no solution, or a project opened on its own: hand over its projects instead.
        var projects = workspace.Projects ?? [];
        if (projects.Count > 0)
            client.Notify("project/open", new { projects = projects.Select(p => new Uri(p).AbsoluteUri).ToArray() });

        return Task.CompletedTask;
    }

    private static string? FindSolution(string root)
    {
        try
        {
            return Directory.EnumerateFiles(root, "*.sln").Concat(Directory.EnumerateFiles(root, "*.slnx"))
                .OrderBy(p => p, StringComparer.Ordinal)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Environment override, then ~/.dotnet/tools, then PATH.</summary>
    private static string? FindTool(string name, string overrideEnvVar)
    {
        var overridePath = Environment.GetEnvironmentVariable(overrideEnvVar);
        if (!string.IsNullOrEmpty(overridePath))
            return File.Exists(overridePath) ? overridePath : null;

        var exe = OperatingSystem.IsWindows() ? name + ".cmd" : name;

        var toolsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools");
        var inTools = Path.Combine(toolsDir, exe);
        if (File.Exists(inTools)) return inTools;

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, exe);
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }
}
