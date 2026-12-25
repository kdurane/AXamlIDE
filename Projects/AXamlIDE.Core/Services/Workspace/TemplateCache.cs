using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AXamlIDE.Services.Workspace;

/// <summary>What kind of value a template option takes: a check box, a list to pick from, or free text.</summary>
public enum TemplateOptionKind { Bool, Choice, Text }

/// <summary>One value of a choice option ("CommunityToolkit", "Use CommunityToolkit as the MVVM toolkit").</summary>
public sealed record TemplateChoice(string Value, string Label, string Description);

/// <summary>
/// A template option other than the framework (Do not use top-level statements, MVVM toolkit...): its parameter
/// name, how dotnet new takes it ("--use-program-main"), and what to show for it.
/// </summary>
public sealed record TemplateOption(
    string Name, string CliName, string Label, string Description, TemplateOptionKind Kind, string Default,
    IReadOnlyList<TemplateChoice> Choices);

/// <summary>
/// One version of a template (the SDK installs one per .NET version, Console App for net8.0, net10.0...):
/// the frameworks it targets and its options. dotnet new picks the version from the framework given.
/// </summary>
public sealed record TemplateVariant(
    int Precedence, IReadOnlyList<string> Frameworks, string? DefaultFramework, string FrameworkCliName,
    IReadOnlyList<TemplateOption> Options);

/// <summary>
/// Reads the template engine's own cache of installed templates (~/.templateengine/dotnetcli/SDK/templatecache.json,
/// written by any dotnet new list): unlike the list's table it has each template's description, platforms,
/// frameworks and options. Each language of a template is its own entry; its versions are its variants.
/// </summary>
public static class TemplateCache
{
    /// <summary>Parameters the dialog never shows: the name, language and type it sets itself, restore (always on), the framework (its own box).</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
        { "name", "language", "type", "skipRestore", "Framework", "TargetFrameworkOverride", "editorTreatAs" };

    /// <summary>The cache for the SDK <paramref name="sdkVersion"/> (dotnet --version), under DOTNET_CLI_HOME or the home folder.</summary>
    public static string PathFor(string sdkVersion)
    {
        var home = System.Environment.GetEnvironmentVariable("DOTNET_CLI_HOME") is { Length: > 0 } cliHome
            ? cliHome
            : System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".templateengine", "dotnetcli", sdkVersion.Trim(), "templatecache.json");
    }

    /// <summary>The project (and solution) templates in a cache file; null when it isn't there or can't be read.</summary>
    public static IReadOnlyList<ProjectTemplate>? Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            return Parse(document.RootElement);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    public static IReadOnlyList<ProjectTemplate> Parse(JsonElement root)
    {
        var entries = new List<Entry>();
        foreach (var info in root.GetProperty("TemplateInfo").EnumerateArray())
        {
            var tags = info.TryGetProperty("TagsCollection", out var collection) ? collection : default;
            var type = String(tags, "type");
            if (type is not ("project" or "solution"))
                continue;
            var shortName = info.TryGetProperty("ShortNameList", out var shortNames) && shortNames.ValueKind == JsonValueKind.Array
                ? shortNames.EnumerateArray().Select(name => name.GetString()).FirstOrDefault(name => !string.IsNullOrEmpty(name))
                : null;
            var name = String(info, "Name");
            if (shortName is null || name is null)
                continue;
            entries.Add(new Entry(
                String(info, "GroupIdentity") is { Length: > 0 } group ? group : String(info, "Identity") ?? shortName,
                String(tags, "language") ?? "",
                name, shortName, String(info, "Description") ?? "", String(info, "Author") ?? "",
                info.TryGetProperty("Classifications", out var classifications) && classifications.ValueKind == JsonValueKind.Array
                    ? [.. classifications.EnumerateArray().Select(tag => tag.GetString() ?? "").Where(tag => tag.Length > 0)]
                    : [],
                info.TryGetProperty("Precedence", out var precedence) && precedence.TryGetInt32(out var number) ? number : 0,
                Variant(info)));
        }

        // One template per group and language; its newest version (highest precedence) names and describes it.
        return [.. entries
            .GroupBy(entry => (entry.Group, entry.Language))
            .Select(group =>
            {
                var versions = group.OrderByDescending(entry => entry.Precedence).ToList();
                var newest = versions[0];
                return new ProjectTemplate(newest.Name, newest.ShortName, newest.Language.Length > 0 ? [newest.Language] : [], newest.Tags)
                {
                    Description = newest.Description,
                    Author = newest.Author,
                    Language = newest.Language.Length > 0 ? newest.Language : null,
                    GroupIdentity = group.Key.Group,
                    Variants = [.. versions.Select(entry => entry.Variant)]
                };
            })];
    }

    private sealed record Entry(
        string Group, string Language, string Name, string ShortName, string Description, string Author,
        IReadOnlyList<string> Tags, int Precedence, TemplateVariant Variant);

    private static TemplateVariant Variant(JsonElement info)
    {
        var host = HostSymbols(info);
        var frameworks = new List<string>();
        string? defaultFramework = null;
        var frameworkCli = "--framework";
        var options = new List<TemplateOption>();
        if (info.TryGetProperty("Parameters", out var parameters) && parameters.ValueKind == JsonValueKind.Array)
        {
            foreach (var parameter in parameters.EnumerateArray())
            {
                var name = String(parameter, "Name");
                if (name is null || String(parameter, "Type") is { } kind && kind != "parameter")
                    continue;
                host.TryGetValue(name, out var symbol);
                var cliName = "--" + (symbol.LongName is { Length: > 0 } longName ? longName : name);
                var dataType = String(parameter, "DataType")?.ToLowerInvariant();
                var choices = Choices(parameter);

                if (name.Equals("Framework", StringComparison.OrdinalIgnoreCase) && dataType == "choice")
                {
                    frameworks.AddRange(choices.Select(choice => choice.Value));
                    defaultFramework = String(parameter, "DefaultValue");
                    frameworkCli = cliName;
                    continue;
                }
                if (Skipped.Contains(name) || symbol.IsHidden)
                    continue;
                var optionKind = dataType switch
                {
                    "bool" or "boolean" => TemplateOptionKind.Bool,
                    "choice" when choices.Count > 1 => TemplateOptionKind.Choice,
                    "text" => TemplateOptionKind.Text,   // not "string": those are the web templates' sign-in settings
                    _ => (TemplateOptionKind?)null
                };
                if (optionKind is not { } optionType)
                    continue;
                var description = String(parameter, "Description") ?? "";
                var label = String(parameter, "DisplayName") is { Length: > 0 } displayName
                    ? displayName.Replace("_", "")   // "Do not use _top-level statements": an access key, not text
                    : optionType == TemplateOptionKind.Bool && description.Length > 0 ? description : Words(name);
                options.Add(new TemplateOption(name, cliName, label, description, optionType, String(parameter, "DefaultValue") ?? "", choices));
            }
        }
        return new TemplateVariant(
            info.TryGetProperty("Precedence", out var precedence) && precedence.TryGetInt32(out var number) ? number : 0,
            frameworks, defaultFramework, frameworkCli, options);
    }

    private static List<TemplateChoice> Choices(JsonElement parameter)
    {
        if (!parameter.TryGetProperty("Choices", out var choices) || choices.ValueKind != JsonValueKind.Object)
            return [];
        return [.. choices.EnumerateObject().Select(choice => new TemplateChoice(
            choice.Name,
            String(choice.Value, "DisplayName") is { Length: > 0 } label ? label.Replace("_", "") : choice.Name,
            String(choice.Value, "Description") ?? ""))];
    }

    /// <summary>The host file's names and hidden flags per parameter ("UseProgramMain" is --use-program-main).</summary>
    private static Dictionary<string, (string? LongName, bool IsHidden)> HostSymbols(JsonElement info)
    {
        var symbols = new Dictionary<string, (string?, bool)>(StringComparer.OrdinalIgnoreCase);
        if (String(info, "HostData") is not { Length: > 0 } hostData)
            return symbols;
        try
        {
            using var host = JsonDocument.Parse(hostData);
            if (!host.RootElement.TryGetProperty("symbolInfo", out var symbolInfo) || symbolInfo.ValueKind != JsonValueKind.Object)
                return symbols;
            foreach (var symbol in symbolInfo.EnumerateObject())
            {
                var hidden = symbol.Value.TryGetProperty("isHidden", out var isHidden)
                             && (isHidden.ValueKind == JsonValueKind.True
                                 || isHidden.ValueKind == JsonValueKind.String && isHidden.GetString()?.Equals("true", StringComparison.OrdinalIgnoreCase) == true);
                symbols[symbol.Name] = (String(symbol.Value, "longName"), hidden);
            }
        }
        catch (JsonException)
        {
        }
        return symbols;
    }

    private static string? String(JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>"MVVMToolkit" → "MVVM toolkit", "AvaloniaVersion" → "Avalonia version": a label for an option without one.</summary>
    public static string Words(string name)
    {
        var words = new List<string>();
        var start = 0;
        for (var i = 1; i <= name.Length; i++)
        {
            var boundary = i == name.Length
                           || char.IsUpper(name[i]) && (char.IsLower(name[i - 1]) || i + 1 < name.Length && char.IsLower(name[i + 1]));
            if (!boundary)
                continue;
            var word = name[start..i];
            words.Add(words.Count > 0 && word.Skip(1).All(char.IsLower) ? word.ToLowerInvariant() : word);
            start = i;
        }
        var text = string.Join(" ", words);
        return text.Length > 0 ? char.ToUpperInvariant(text[0]) + text[1..] : name;
    }
}

/// <summary>Target framework monikers as people say them: "net10.0" is ".NET 10.0 (Long Term Support)".</summary>
public static class FrameworkNames
{
    /// <summary>
    /// When Microsoft stops supporting .NET <paramref name="major"/> (5 and later): each comes out in November of
    /// 2015 + major; even versions (LTS) get three years, odd ones (STS) two (18 months before .NET 9, already past).
    /// </summary>
    public static DateTime EndOfSupport(int major)
        => new(2015 + major + (major % 2 == 0 ? 3 : 2), 11, 10);

    public static string Display(string moniker) => Display(moniker, DateTime.Today);

    /// <summary>The name, with "(Out of support)" once <paramref name="today"/> is past the version's end of support.</summary>
    public static string Display(string moniker, DateTime today)
    {
        if (moniker.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase))
            return ".NET Standard " + moniker["netstandard".Length..];
        if (moniker.StartsWith("netcoreapp", StringComparison.OrdinalIgnoreCase))
            return ".NET Core " + moniker["netcoreapp".Length..];
        if (moniker.StartsWith("net", StringComparison.OrdinalIgnoreCase) && Version.TryParse(moniker[3..], out var version))
        {
            if (version.Major >= 5)
                return $".NET {version.Major}.{Math.Max(version.Minor, 0)}" + (today > EndOfSupport(version.Major)
                    ? " (Out of support)"
                    : version.Major % 2 == 0 ? " (Long Term Support)" : " (Standard Term Support)");
        }
        if (moniker.Length is 5 or 6 && moniker.StartsWith("net", StringComparison.OrdinalIgnoreCase) && moniker[3..].All(char.IsDigit))
            return ".NET Framework " + string.Join(".", moniker[3..].ToCharArray());   // net48 → 4.8, net472 → 4.7.2
        return moniker;
    }

    /// <summary>Newest first: net11.0, net10.0, net8.0, then .NET Standard and anything else.</summary>
    public static IEnumerable<string> Ordered(IEnumerable<string> monikers)
        => monikers.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(moniker => moniker.StartsWith("net", StringComparison.OrdinalIgnoreCase) && Version.TryParse(moniker[3..], out _) ? 0 : 1)
            .ThenByDescending(moniker => Version.TryParse(moniker.Length > 3 ? moniker[3..] : "", out var version) ? version : new Version(0, 0))
            .ThenBy(moniker => moniker, StringComparer.OrdinalIgnoreCase);
}
