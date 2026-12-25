using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Services.Processes;

namespace AXamlIDE.Services.Workspace;

/// <summary>
/// A project template installed for <c>dotnet new</c> ("Avalonia .NET MVVM App", avalonia.mvvm). From the template
/// cache (<see cref="TemplateCache"/>) it's one language of it, with a description and its versions
/// (<see cref="Variants"/>: the frameworks and options); from the plain list only the name, languages and tags.
/// </summary>
public sealed record ProjectTemplate(string Name, string ShortName, IReadOnlyList<string> Languages, IReadOnlyList<string> Tags)
{
    /// <summary>Platforms among the tags (the rest are project types: Desktop, Console, Test...).</summary>
    public static readonly IReadOnlySet<string> PlatformTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "Windows", "Linux", "macOS", "Android", "iOS", "tvOS", "Mac Catalyst", "Browser", "WebAssembly", "Azure", "Cloud" };

    /// <summary>Tags that say nothing about a template, left out of its chips and the type filter.</summary>
    private static readonly IReadOnlySet<string> NoiseTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Common", "Xaml" };

    public string Description { get; init; } = "";
    public string Author { get; init; } = "";

    /// <summary>This entry's language ("C#"), passed as --language; null when the template has none or came from the list.</summary>
    public string? Language { get; init; }

    /// <summary>The template engine's group: the same template across .NET versions (the recent list remembers it).</summary>
    public string GroupIdentity { get; init; } = "";

    /// <summary>Its versions, newest (highest precedence) first; empty when it came from the plain list.</summary>
    public IReadOnlyList<TemplateVariant> Variants { get; init; } = [];

    /// <summary>Remembered by the recent list: the group and the language.</summary>
    public string Key => $"{(GroupIdentity.Length > 0 ? GroupIdentity : ShortName)}|{Language}";

    public bool IsAvalonia => ShortName.StartsWith("avalonia", StringComparison.OrdinalIgnoreCase)
                              || Tags.Contains("Avalonia", StringComparer.OrdinalIgnoreCase);

    /// <summary>Windows-only UI frameworks among the tags.</summary>
    private static readonly IReadOnlySet<string> WindowsOnlyTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "WPF", "WinForms", "Windows Forms", "WinUI", "UWP" };

    /// <summary>
    /// Makes an app that only builds and runs on Windows (WPF, Windows Forms, WinUI, or Windows its only platform):
    /// New Project leaves these out on Linux and macOS.
    /// </summary>
    public bool IsWindowsOnly => Tags.Any(WindowsOnlyTags.Contains)
                                 || Platforms.ToList() is [var only] && only.Equals("Windows", StringComparison.OrdinalIgnoreCase);

    /// <summary>Every framework any version targets, newest first (dotnet new picks the version from the one given).</summary>
    public IReadOnlyList<string> Frameworks => [.. FrameworkNames.Ordered(Variants.SelectMany(variant => variant.Frameworks))];

    /// <summary>The framework the newest version uses when none is given.</summary>
    public string? DefaultFramework => Variants.FirstOrDefault(variant => variant.DefaultFramework is { Length: > 0 })?.DefaultFramework
                                       ?? Frameworks.FirstOrDefault();

    /// <summary>The version that makes <paramref name="framework"/> (the newest that targets it), else the newest.</summary>
    public TemplateVariant? VariantFor(string? framework)
        => Variants.FirstOrDefault(variant => framework is not null && variant.Frameworks.Contains(framework, StringComparer.OrdinalIgnoreCase))
           ?? Variants.FirstOrDefault();

    public IEnumerable<string> Platforms => Tags.Where(PlatformTags.Contains);

    public IEnumerable<string> ProjectTypes => Tags.Where(tag => !PlatformTags.Contains(tag) && !NoiseTags.Contains(tag));

    /// <summary>The chips under its name: language, then platforms, then project types.</summary>
    public IReadOnlyList<string> Chips => [.. Languages.Concat(Platforms).Concat(ProjectTypes).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>"C#, F#  ·  Desktop, Xaml, Avalonia": its languages and tags, for a list.</summary>
    public string Summary => string.Join("  ·  ", new[] { string.Join(", ", Languages), string.Join(", ", Tags) }.Where(part => part.Length > 0));

    /// <summary>The picture in the list (Styles/IconResources.axaml, Icon.Template.*), by what kind of project it makes.</summary>
    public string IconKey
    {
        get
        {
            bool Has(params string[] tags) => tags.Any(tag => Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
            if (Has("Test") || ShortName.Contains("test", StringComparison.OrdinalIgnoreCase))
                return "Icon.Template.Test";
            if (IsAvalonia)
                return Has("Mobile", "Android", "iOS", "Browser") ? "Icon.Template.CrossPlatform" : "Icon.Template.Avalonia";
            if (Has("Mobile", "Android", "iOS", "MAUI"))
                return "Icon.Template.CrossPlatform";
            if (Has("Web", "Blazor", "WebAssembly", "Razor Pages", "MVC", "API", "Web API"))
                return "Icon.Template.Web";
            if (Has("Worker", "Service", "gRPC", "Cloud", "Aspire"))
                return "Icon.Template.Service";
            if (Has("Console"))
                return "Icon.Template.Console";
            if (Has("Library"))
                return "Icon.Template.Library";
            if (Has("Desktop", "WPF", "WinForms"))
                return "Icon.Template.Desktop";
            return "Icon.CSharpProject";
        }
    }
}

/// <summary>A template package with a newer version on NuGet (Avalonia.Templates 12.1.4, 12.2.1 out).</summary>
public sealed record TemplateUpdate(string Package, string Current, string Latest)
{
    /// <summary>"Avalonia.Templates@12.2.1": what <c>dotnet new install</c> takes, and what Skip This Version remembers.</summary>
    public string Key => $"{Package}@{Latest}";
}

/// <summary>What the New Project wizard asks for ("Configure your new project").</summary>
public sealed record NewProjectRequest(
    ProjectTemplate Template,
    string ProjectName,
    string Location,
    string SolutionName,
    bool SolutionInProjectFolder,
    string? ExistingSolution = null)
{
    /// <summary>The target framework ("net10.0"), or null for the template's default.</summary>
    public string? Framework { get; init; }

    /// <summary>Options that differ from their defaults, by parameter name ("UseProgramMain" → "true").</summary>
    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// What follows <c>dotnet new</c>: the template, name and folder, then its language, framework and the changed
    /// options, as the version of the template that makes the framework names them.
    /// </summary>
    public IReadOnlyList<string> TemplateArguments()
    {
        List<string> arguments = ["new", Template.ShortName, "--name", ProjectName, "--output", ProjectFolder];
        if (Template.Language is { Length: > 0 } language)
            arguments.AddRange(["--language", language]);
        var variant = Template.VariantFor(Framework);
        if (Framework is { Length: > 0 } framework && variant?.Frameworks.Contains(framework, StringComparer.OrdinalIgnoreCase) == true)
            arguments.AddRange([variant.FrameworkCliName, framework]);
        foreach (var option in variant?.Options ?? [])
            if (Options.TryGetValue(option.Name, out var value) && !string.Equals(value, option.Default, StringComparison.OrdinalIgnoreCase))
                arguments.AddRange([option.CliName, value]);
        return arguments;
    }

    /// <summary>
    /// Where things go. Together: Location/Name holds the solution and the project. Apart (the usual default):
    /// Location/SolutionName holds the solution, with the project in a folder of its own inside it. Added to
    /// <see cref="ExistingSolution"/> (Add > New Project...): the project goes in Location/Name, the solution stays.
    /// </summary>
    public string SolutionFolder => ExistingSolution is { } existing
        ? Path.GetDirectoryName(existing)!
        : SolutionInProjectFolder
            ? Path.Combine(Location, ProjectName)
            : Path.Combine(Location, SolutionName);

    public string ProjectFolder => ExistingSolution is not null
        ? Path.Combine(Location, ProjectName)
        : Path.Combine(SolutionFolder, SolutionInProjectFolder ? "" : ProjectName).TrimEnd(Path.DirectorySeparatorChar);
}

/// <summary>Lists the installed project templates and creates a solution from one (the New Project wizard).</summary>
public static class ProjectTemplates
{
    public const string AvaloniaTemplatesPackage = "Avalonia.Templates";

    private static readonly Dictionary<string, string> Environment = new()
    {
        ["DOTNET_NOLOGO"] = "1",
        ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    };

    /// <summary>
    /// The installed project templates; null when dotnet couldn't list them. <c>dotnet new list</c> brings the
    /// template engine's cache up to date, which is then read for the descriptions, frameworks and options
    /// (<see cref="TemplateCache"/>); without it, the list's own table.
    /// </summary>
    public static async Task<IReadOnlyList<ProjectTemplate>?> ListAsync(CancellationToken ct)
    {
        var listed = await ListTableAsync(ct);
        if (listed is null)
            return null;
        var version = new List<string>();
        try
        {
            if (await LineProcess.RunAsync("dotnet", System.Environment.CurrentDirectory, ["--version"], line => { lock (version) version.Add(line); }, ct, Environment) == 0
                && version.FirstOrDefault(line => line.Trim().Length > 0) is { } sdk
                && TemplateCache.Read(TemplateCache.PathFor(sdk)) is { Count: > 0 } cached)
                return cached;
        }
        catch (Win32Exception)
        {
        }
        return listed;
    }

    private static async Task<IReadOnlyList<ProjectTemplate>?> ListTableAsync(CancellationToken ct)
    {
        var lines = new List<string>();
        try
        {
            var exitCode = await LineProcess.RunAsync("dotnet", System.Environment.CurrentDirectory,
                ["new", "list", "--type", "project"], line => { lock (lines) lines.Add(line); }, ct, Environment);
            if (exitCode != 0)
                return null;
        }
        catch (Win32Exception)
        {
            return null;
        }

        lock (lines)
            return ParseList(lines);
    }

    /// <summary>Reads <c>dotnet new list</c>'s table (see <see cref="Rows"/>).</summary>
    public static IReadOnlyList<ProjectTemplate> ParseList(IReadOnlyList<string> lines)
    {
        var templates = new List<ProjectTemplate>();
        foreach (var row in Rows(lines))
        {
            var name = row[0];
            var shortName = row[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            if (name.Length == 0 || shortName is null)
                continue;
            var languages = row[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(language => language.Trim('[', ']')).ToList();
            var tags = row[3].Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            templates.Add(new ProjectTemplate(name, shortName, languages, tags));
        }

        return templates;
    }

    /// <summary>
    /// The template packages with a newer version on NuGet (<c>dotnet new update --check-only</c>): empty when they're
    /// all up to date, null when dotnet couldn't check (offline, no SDK).
    /// </summary>
    public static async Task<IReadOnlyList<TemplateUpdate>?> CheckUpdatesAsync(CancellationToken ct)
    {
        var lines = new List<string>();
        try
        {
            var exitCode = await LineProcess.RunAsync("dotnet", System.Environment.CurrentDirectory,
                ["new", "update", "--check-only"], line => { lock (lines) lines.Add(line); }, ct, Environment);
            if (exitCode != 0)
                return null;
        }
        catch (Win32Exception)
        {
            return null;
        }

        lock (lines)
            return ParseUpdates(lines);
    }

    /// <summary>Reads <c>dotnet new update --check-only</c>'s table: Package, Current, Latest.</summary>
    public static IReadOnlyList<TemplateUpdate> ParseUpdates(IReadOnlyList<string> lines)
        => [.. Rows(lines)
            .Where(row => row[0].Length > 0 && row[1].Length > 0 && row[2].Length > 0 && !row[0].Contains(' '))
            .Select(row => new TemplateUpdate(row[0], row[1], row[2]))];

    /// <summary>Install each package's newer version (<c>dotnet new install Package@Latest</c>), one after another.</summary>
    public static async Task UpdateAsync(IEnumerable<TemplateUpdate> updates, Action<string> onLine, CancellationToken ct)
    {
        foreach (var update in updates)
            await RunAsync(System.Environment.CurrentDirectory, ["new", "install", update.Key], onLine, ct);
    }

    /// <summary>
    /// The rows of a table dotnet prints, each cell trimmed (missing cells are ""). Its line of dashes under the
    /// headings gives each column's start and width, so cells with spaces in them ("Console App") are read whole.
    /// Lines before the headings are skipped; the table ends at the first blank line.
    /// </summary>
    private static IEnumerable<string[]> Rows(IReadOnlyList<string> lines)
    {
        var dashes = -1;
        for (var i = 0; i < lines.Count && dashes < 0; i++)
            if (lines[i].TrimStart().StartsWith("---", StringComparison.Ordinal))
                dashes = i;
        if (dashes < 0)
            yield break;

        var columns = Columns(lines[dashes]);
        if (columns.Count < 2)
            yield break;

        foreach (var line in lines.Skip(dashes + 1))
        {
            if (string.IsNullOrWhiteSpace(line))
                yield break;
            var row = new string[Math.Max(columns.Count, 4)];
            for (var index = 0; index < row.Length; index++)
                row[index] = index >= columns.Count || columns[index].Start >= line.Length
                    ? ""
                    : line.Substring(columns[index].Start, Math.Min(columns[index].Width, line.Length - columns[index].Start)).Trim();
            yield return row;
        }
    }

    /// <summary>Each run of dashes: where the column starts and how wide it is (up to the next column, or the line's end).</summary>
    private static List<(int Start, int Width)> Columns(string dashLine)
    {
        var starts = new List<int>();
        for (var i = 0; i < dashLine.Length; i++)
            if (dashLine[i] == '-' && (i == 0 || dashLine[i - 1] == ' '))
                starts.Add(i);
        return [.. starts.Select((start, index) => (start, index + 1 < starts.Count ? starts[index + 1] - start : int.MaxValue / 2))];
    }

    /// <summary>Why the request can't be created (a bad name, a folder that's already there), or null when it can.</summary>
    public static string? Problem(NewProjectRequest request)
    {
        if (NameProblem(request.ProjectName, "project") is { } project)
            return project;
        if (request.ExistingSolution is null && !request.SolutionInProjectFolder && NameProblem(request.SolutionName, "solution") is { } solution)
            return solution;
        if (string.IsNullOrWhiteSpace(request.Location) || !Path.IsPathRooted(request.Location))
            return "Choose a location for the project.";
        var folder = request.ExistingSolution is null ? request.SolutionFolder : request.ProjectFolder;
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            return $"'{folder}' already exists and isn't empty.";
        return null;
    }

    private static string? NameProblem(string name, string what)
    {
        if (string.IsNullOrWhiteSpace(name))
            return $"Enter a {what} name.";
        if (name != name.Trim() || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\'))
            return $"The {what} name can't contain spaces at either end or any of these: / \\ : * ? \" < > |";
        if (name is "." or "..")
            return $"'{name}' can't be a {what} name.";
        return null;
    }

    /// <summary>
    /// Create the project from its template, then a solution holding it (and any other projects the template made,
    /// as multi-platform templates do), or add them to <see cref="NewProjectRequest.ExistingSolution"/>. Returns the
    /// solution's path. Throws <see cref="InvalidOperationException"/> with dotnet's message when a step fails.
    /// </summary>
    public static async Task<string> CreateAsync(NewProjectRequest request, Action<string> onLine, CancellationToken ct)
    {
        if (Problem(request) is { } problem)
            throw new InvalidOperationException(problem);

        if (request.ExistingSolution is { } existingSolution)
        {
            Directory.CreateDirectory(request.ProjectFolder);
            await RunAsync(request.ProjectFolder, request.TemplateArguments(), onLine, ct);
            var made = ProjectsIn(request.ProjectFolder);
            if (made.Count > 0)
                await RunAsync(request.SolutionFolder, ["sln", existingSolution, "add", .. made], onLine, ct);
            return existingSolution;
        }

        Directory.CreateDirectory(request.SolutionFolder);
        await RunAsync(request.SolutionFolder, request.TemplateArguments(), onLine, ct);

        var solutionName = request.SolutionInProjectFolder ? request.ProjectName : request.SolutionName;
        var existing = SolutionsIn(request.SolutionFolder);
        if (existing.Count == 1)
            return existing[0];   // the template made its own solution

        await RunAsync(request.SolutionFolder, ["new", "sln", "--name", solutionName, "--output", request.SolutionFolder], onLine, ct);
        var solution = SolutionsIn(request.SolutionFolder).FirstOrDefault(path => Path.GetFileNameWithoutExtension(path) == solutionName)
                       ?? throw new InvalidOperationException("dotnet new sln didn't create a solution.");

        var projects = ProjectsIn(request.ProjectFolder);
        if (projects.Count > 0)
            await RunAsync(request.SolutionFolder, ["sln", solution, "add", .. projects], onLine, ct);
        return solution;
    }

    /// <summary>The project files a template made (every *.*proj under the folder, not in bin/obj).</summary>
    private static List<string> ProjectsIn(string folder)
        => [.. Directory.EnumerateFiles(folder, "*.*proj", SearchOption.AllDirectories)
            .Where(path => path.EndsWith("proj", StringComparison.OrdinalIgnoreCase) && !IsBuildOutput(folder, path))];

    /// <summary>Install the Avalonia templates (<c>dotnet new install Avalonia.Templates</c>).</summary>
    public static Task InstallAvaloniaTemplatesAsync(Action<string> onLine, CancellationToken ct)
        => RunAsync(System.Environment.CurrentDirectory, ["new", "install", AvaloniaTemplatesPackage], onLine, ct);

    private static async Task RunAsync(string folder, IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken ct)
    {
        var lines = new List<string>();
        int exitCode;
        try
        {
            exitCode = await LineProcess.RunAsync("dotnet", folder, arguments, line =>
            {
                lock (lines) lines.Add(line);
                onLine(line);
            }, ct, Environment);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"Couldn't run dotnet ({ex.Message}). Is the .NET SDK installed?");
        }

        if (exitCode != 0)
            lock (lines)
                throw new InvalidOperationException(
                    lines.LastOrDefault(line => line.Contains("error", StringComparison.OrdinalIgnoreCase))?.Trim()
                    ?? lines.LastOrDefault(line => line.Trim().Length > 0)?.Trim()
                    ?? $"dotnet {arguments[0]} {arguments[1]} failed ({exitCode}).");
    }

    private static List<string> SolutionsIn(string folder)
        => [.. Directory.EnumerateFiles(folder, "*.sln").Concat(Directory.EnumerateFiles(folder, "*.slnx")).Distinct()];

    private static bool IsBuildOutput(string root, string path)
        => Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar)
            .Any(part => part.Equals("bin", StringComparison.OrdinalIgnoreCase) || part.Equals("obj", StringComparison.OrdinalIgnoreCase));
}
