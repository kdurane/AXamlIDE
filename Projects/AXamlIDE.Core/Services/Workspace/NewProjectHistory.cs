using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AXamlIDE.Services.Workspace;

/// <summary>What New Project remembers: the templates last used (<see cref="ProjectTemplate.Key"/>, newest first) and the framework last picked.</summary>
public sealed record NewProjectMemory(IReadOnlyList<string> RecentTemplates, string? Framework)
{
    public static NewProjectMemory Empty { get; } = new([], null);
}

/// <summary>
/// The New Project dialog's memory, in new-project.json beside settings.json: the "Recent project templates"
/// list and the framework to start on. Losing it only loses the history, so nothing here throws.
/// </summary>
public sealed class NewProjectHistory(string? storePath = null)
{
    public const int MaxRecent = 6;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string StorePath { get; } = storePath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "AXamlIDE", "new-project.json");

    public NewProjectMemory Load()
    {
        try
        {
            return JsonSerializer.Deserialize<NewProjectMemory>(File.ReadAllText(StorePath)) is { } memory
                ? memory with { RecentTemplates = memory.RecentTemplates ?? [] }
                : NewProjectMemory.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return NewProjectMemory.Empty;
        }
    }

    /// <summary>A project was made from <paramref name="templateKey"/> with <paramref name="framework"/>: it goes to the top.</summary>
    public void Used(string templateKey, string? framework)
    {
        var memory = Load();
        Save(memory with
        {
            RecentTemplates = Used(memory.RecentTemplates, templateKey),
            Framework = framework ?? memory.Framework
        });
    }

    public static IReadOnlyList<string> Used(IReadOnlyList<string> recent, string templateKey)
        => [.. recent.Where(key => key != templateKey).Prepend(templateKey).Take(MaxRecent)];

    private void Save(NewProjectMemory memory)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            var temp = StorePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(memory, JsonOptions));
            File.Move(temp, StorePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
