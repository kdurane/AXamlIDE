using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace AXamlIDE.Services.Running;

/// <summary>
/// One profile from a project's <c>Properties/launchSettings.json</c>: how Run and Debug start the program (its
/// arguments, environment variables, working folder). Only "Project" profiles can be started here (<see cref="CanRun"/>);
/// WSL2, MsixPackage, IIS, IISExpress, Docker and Executable ones need what this machine or IDE doesn't have.
/// </summary>
public sealed record LaunchProfile(
    string Name,
    string CommandName,
    string? CommandLineArgs,
    string? WorkingDirectory,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    string? ApplicationUrl)
{
    public bool CanRun => string.Equals(CommandName, "Project", StringComparison.OrdinalIgnoreCase);

    /// <summary>The program's arguments, split as a command line is (quotes group, \" is a quote).</summary>
    public IReadOnlyList<string> Arguments => LaunchProfiles.SplitArguments(CommandLineArgs);

    /// <summary>
    /// The environment the program gets from the profile: its variables, plus ASPNETCORE_URLS from applicationUrl
    /// (as <c>dotnet run</c> does) unless the profile sets that itself. %NAME% in values is expanded.
    /// </summary>
    public Dictionary<string, string> Environment()
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in EnvironmentVariables)
            environment[name] = System.Environment.ExpandEnvironmentVariables(value);
        if (!string.IsNullOrWhiteSpace(ApplicationUrl) && !environment.ContainsKey("ASPNETCORE_URLS"))
            environment["ASPNETCORE_URLS"] = ApplicationUrl;
        return environment;
    }

    /// <summary>The working folder: the profile's (relative to the project's folder), else <paramref name="fallback"/>.</summary>
    public string WorkingDirectoryOr(string projectDirectory, string fallback)
    {
        if (string.IsNullOrWhiteSpace(WorkingDirectory))
            return fallback;
        var expanded = System.Environment.ExpandEnvironmentVariables(WorkingDirectory)
            .Replace("$(ProjectDir)", projectDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        return Path.GetFullPath(Path.Combine(projectDirectory, expanded));
    }
}

/// <summary>Reads launch profiles (<c>Properties/launchSettings.json</c> beside a project).</summary>
public static class LaunchProfiles
{
    private static readonly JsonDocumentOptions Options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>Where a project's launch settings are.</summary>
    public static string PathFor(string projectPath)
        => Path.Combine(Path.GetDirectoryName(projectPath) ?? "", "Properties", "launchSettings.json");

    /// <summary>The project's profiles that can be started here, in file order (the first is the default); empty without a file.</summary>
    public static IReadOnlyList<LaunchProfile> ReadRunnable(string projectPath)
    {
        var path = PathFor(projectPath);
        try
        {
            return File.Exists(path) ? [.. Parse(File.ReadAllText(path)).Where(profile => profile.CanRun)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Every profile in a launchSettings.json's text, in order; empty when it isn't valid JSON.</summary>
    public static IReadOnlyList<LaunchProfile> Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, Options);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("profiles", out var profiles)
                || profiles.ValueKind != JsonValueKind.Object)
                return [];

            var result = new List<LaunchProfile>();
            foreach (var profile in profiles.EnumerateObject())
            {
                if (profile.Value.ValueKind != JsonValueKind.Object)
                    continue;
                var environment = new Dictionary<string, string>(StringComparer.Ordinal);
                if (profile.Value.TryGetProperty("environmentVariables", out var variables) && variables.ValueKind == JsonValueKind.Object)
                    foreach (var variable in variables.EnumerateObject())
                        environment[variable.Name] = variable.Value.ValueKind == JsonValueKind.String ? variable.Value.GetString() ?? "" : variable.Value.GetRawText();

                result.Add(new LaunchProfile(
                    profile.Name,
                    Text(profile.Value, "commandName") ?? "Project",
                    Text(profile.Value, "commandLineArgs"),
                    Text(profile.Value, "workingDirectory"),
                    environment,
                    Text(profile.Value, "applicationUrl")));
            }

            return result;
        }
        catch (JsonException)
        {
            return [];
        }

        static string? Text(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    /// <summary>
    /// A command line's arguments: split at spaces outside double quotes; quotes are dropped; \" is a literal quote.
    /// </summary>
    public static IReadOnlyList<string> SplitArguments(string? commandLine)
    {
        var arguments = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine))
            return arguments;

        var current = new StringBuilder();
        var inQuotes = false;
        var hasArgument = false;   // "" is an (empty) argument
        for (var index = 0; index < commandLine.Length; index++)
        {
            var c = commandLine[index];
            if (c == '\\' && index + 1 < commandLine.Length && commandLine[index + 1] == '"')
            {
                current.Append('"');
                hasArgument = true;
                index++;
            }
            else if (c == '"')
            {
                inQuotes = !inQuotes;
                hasArgument = true;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (hasArgument)
                    arguments.Add(current.ToString());
                current.Clear();
                hasArgument = false;
            }
            else
            {
                current.Append(c);
                hasArgument = true;
            }
        }

        if (hasArgument)
            arguments.Add(current.ToString());
        return arguments;
    }
}
