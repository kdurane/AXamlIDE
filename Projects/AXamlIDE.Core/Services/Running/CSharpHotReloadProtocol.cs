using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AXamlIDE.RoslynExtension;

namespace AXamlIDE.Services.Running;

/// <summary>
/// C# hot reload's pieces that don't need the app: the runtime's capabilities, the request to the hook in the running
/// program ("csharp updates", see Projects/AXamlIDE.PreviewHook/CodeReload.cs), and what happened as a status line.
/// </summary>
public static class CSharpHotReloadProtocol
{
    /// <summary>
    /// What a running .NET program can take (MetadataUpdater's capabilities). .NET 8's set, which .NET 9 and later
    /// have too (they add AddFieldRva only): asking a running program would mean waiting for it.
    /// </summary>
    public static IReadOnlyList<string> Capabilities { get; } =
    [
        "Baseline", "AddMethodToExistingType", "AddStaticFieldToExistingType", "AddInstanceFieldToExistingType",
        "NewTypeDefinition", "ChangeCustomAttributes", "UpdateParameters", "GenericUpdateMethod",
        "GenericAddMethodToExistingType", "GenericAddFieldToExistingType"
    ];

    /// <summary>The environment a program needs for the runtime to take changes (only its Debug-built assemblies do).</summary>
    public const string ModifiableAssembliesVariable = "DOTNET_MODIFIABLE_ASSEMBLIES";

    public static string Request(IReadOnlyList<HotReloadModuleUpdate> updates)
        => "csharp " + Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(updates)));

    /// <summary>
    /// The status line for an update from the extension (<paramref name="update"/>) and, when it was sent, the app's
    /// answer (<paramref name="appAnswer"/>: "ok n", "skip reason", "error 0 0 message", or null for none).
    /// </summary>
    public static string Describe(HotReloadUpdateResponse update, string? appAnswer)
    {
        switch (update.Status)
        {
            case "none":
                return "C# Hot Reload: no changes the app runs.";
            case "nosession":
                return "C# Hot Reload isn't on for this run: restart the app to see C# changes.";
            case "failed":
                return $"C# Hot Reload failed: {update.Error}. Restart the app to see the change.";
            case "blocked":
                var problem = update.Problems.FirstOrDefault(p => p.IsError);
                if (problem is null)
                    return "C# Hot Reload: the change can't be applied. Restart the app to see it.";
                var where = problem.Path is null ? "" : $"{Path.GetFileName(problem.Path)}({problem.Line}): ";
                // ENC: an edit a running program can't take. Anything else (CS...) is the code not compiling yet.
                return problem.Id.StartsWith("ENC", StringComparison.Ordinal)
                    ? $"C# Hot Reload: {where}{problem.Message} Restart the app to see this change."
                    : $"C# Hot Reload waits for the code to compile: {where}{problem.Message}";
        }
        // "ready": sent to the app.
        var parts = appAnswer?.Split(' ') ?? [];
        return parts switch
        {
            ["ok", ..] => "C# Hot Reload: applied.",
            ["skip", var reason] => "C# Hot Reload: " + Decode(reason),
            ["error", _, _, var message] => $"C# Hot Reload: the app couldn't take the change ({Decode(message).Split('\n', 2)[0].Trim()}).",
            _ => "C# Hot Reload: the app didn't answer (its window isn't up yet?)."
        };
    }

    private static string Decode(string base64)
    {
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        }
        catch (FormatException)
        {
            return base64;
        }
    }
}
