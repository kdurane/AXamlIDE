using System;
using System.IO;
using System.Linq;
using System.Text;

namespace AXamlIDE.Services.Preview;

/// <summary>
/// XAML hot reload's words with the hook in the running app (Projects/AXamlIDE.PreviewHook/HotReload.cs): the request
/// "reload pathInProject xaml [before]" (all base64; before: the XAML the app has now, when known), and its answers ("ok count", "skip reason", "error line column message")
/// as a status line.
/// </summary>
public static class XamlHotReloadProtocol
{
    public static string Request(string filePath, string xaml, string? before = null)
        => $"reload {Encode(PathInProject(filePath))} {Encode(xaml)}"
           + (before is null || before == xaml ? "" : " " + Encode(before));

    /// <summary>The hook's answer (null: none came) as a status line about the file <paramref name="name"/>.</summary>
    public static string Describe(string name, string? answer)
    {
        switch (answer?.Split(' ') ?? [])
        {
            case ["ok", "0"]:
                return $"XAML Hot Reload: {name} isn't on screen; it's used the next time it's shown.";
            case ["ok", "1"]:
                return $"XAML Hot Reload: {name} updated.";
            case ["ok", var count]:
                return $"XAML Hot Reload: {name} updated ({count} on screen).";
            case ["skip", var reason]:
                return $"XAML Hot Reload: {name}: {Decode(reason)}";
            case ["error", var line, var column, var message]:
                var where = line == "0" ? "" : $" line {line}, column {column}";
                return $"XAML Hot Reload: {name}{where}: {Decode(message).Split('\n', 2)[0].Trim()} (the app is unchanged)";
            default:
                return "XAML Hot Reload: the app didn't answer (paused at a breakpoint, or its window isn't up yet).";
        }
    }

    /// <summary>
    /// The file's path inside its project (Views/MainView.axaml), which makes its avares:// address, so relative paths in
    /// it (images, other XAML) resolve as they do when it's compiled: from the folder of the nearest .csproj above it.
    /// </summary>
    public static string PathInProject(string path)
    {
        for (var folder = Path.GetDirectoryName(path); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.csproj").Any())
                return Path.GetRelativePath(folder, path).Replace('\\', '/');
        return Path.GetFileName(path);
    }

    private static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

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
