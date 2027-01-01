using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using AXamlIDE.Models;
using AXamlIDE.Services.Documents;

namespace AXamlIDE.Services.Publishing;

/// <summary>An Android app's version: the name people see (1.2) and the code Android compares (an update can't lower it).</summary>
public sealed record AndroidAppVersion(string Name, int Code);

/// <summary>The project's version, and why it can't be changed from the Publish dialog (null when it can).</summary>
public sealed record AndroidVersionInfo(string Name, string Code, string? ReadOnlyReason);

/// <summary>
/// Reads and changes an Android project's version: ApplicationDisplayVersion and ApplicationVersion in the .csproj.
/// Only plain values there are changed, and only when they are what the build really uses: a version that comes from
/// the manifest, a shared props file or a calculation is shown but left alone.
/// </summary>
public static class AndroidVersionFile
{
    private const string NameProperty = "ApplicationDisplayVersion";
    private const string CodeProperty = "ApplicationVersion";
    private static readonly XNamespace AndroidNamespace = "http://schemas.android.com/apk/res/android";

    /// <summary>The version a build with this profile would have (asks MSBuild, about a second).</summary>
    public static async Task<AndroidVersionInfo> ReadAsync(string projectPath, PublishProfile profile, CancellationToken cancellation = default)
    {
        var text = FileEncodings.Read(await File.ReadAllBytesAsync(projectPath, cancellation)).Text;
        var built = await EvaluateAsync(projectPath, profile, cancellation);
        var manifest = Path.Combine(Path.GetDirectoryName(projectPath)!,
            (built?.Manifest is { Length: > 0 } path ? path : "Properties/AndroidManifest.xml").Replace('\\', '/'));
        return Describe(text, built?.Name, built?.Code, File.Exists(manifest) ? await File.ReadAllTextAsync(manifest, cancellation) : null);
    }

    /// <param name="project">The .csproj's text.</param>
    /// <param name="builtName">What MSBuild says the values are; null when it couldn't be asked.</param>
    /// <param name="manifest">AndroidManifest.xml's text, if there is one.</param>
    internal static AndroidVersionInfo Describe(string project, string? builtName, string? builtCode, string? manifest)
    {
        var name = Find(project, NameProperty);
        var code = Find(project, CodeProperty);
        var shownName = builtName ?? name.Value ?? "1.0";
        var shownCode = builtCode ?? code.Value ?? "1";

        if (manifest is not null && ManifestVersion(manifest) is { } inManifest)
            return new AndroidVersionInfo(inManifest.Name ?? shownName, inManifest.Code ?? shownCode, "The version is set in AndroidManifest.xml.");

        // Not in the project: the SDK's default is 1, so any other code comes from somewhere else.
        var codeIsOurs = code.CanEdit && (code.Value is null ? shownCode == "1" : code.Value == shownCode);
        var nameIsOurs = name.CanEdit && (name.Value is null || name.Value == shownName);
        var isNumber = int.TryParse(shownCode, NumberStyles.None, CultureInfo.InvariantCulture, out _);
        return new AndroidVersionInfo(shownName, shownCode,
            codeIsOurs && nameIsOurs && isNumber ? null : "The version is worked out by the build, not written in the project file.");
    }

    /// <summary>Write the version to the project, leaving the rest of the file (and its encoding) as it was.</summary>
    public static void Write(string projectPath, AndroidAppVersion version)
    {
        var (text, encoding) = FileEncodings.Read(File.ReadAllBytes(projectPath));
        var changed = Change(text, version) ?? throw new InvalidOperationException($"The version in {Path.GetFileName(projectPath)} can't be changed from here.");
        if (changed != text)
            File.WriteAllText(projectPath, changed, encoding);
    }

    /// <summary>The project's text with this version, or null when it isn't written in a simple way.</summary>
    internal static string? Change(string project, AndroidAppVersion version)
        => Set(project, NameProperty, version.Name) is { } named
            ? Set(named, CodeProperty, version.Code.ToString(CultureInfo.InvariantCulture))
            : null;

    private static string? Set(string project, string property, string value)
    {
        var found = Find(project, property);
        if (!found.CanEdit)
            return null;
        var escaped = new XText(value).ToString();
        if (found.Value is not null)
            return found.Value == value ? project : project[..found.Start] + escaped + project[found.End..];

        // New: a line of its own at the end of the first property group.
        if (found.Start < 0)
            return null;
        var newline = project.Contains("\r\n") ? "\r\n" : "\n";
        var lineStart = project.LastIndexOf('\n', found.Start - 1) + 1;
        var indent = project[lineStart..found.Start];
        if (indent.Trim().Length > 0)
            return project[..found.Start] + $"<{property}>{escaped}</{property}>" + project[found.Start..];
        var step = indent.Length == 0 ? "  " : indent;
        return project[..lineStart] + $"{indent}{step}<{property}>{escaped}</{property}>{newline}" + project[lineStart..];
    }

    /// <summary>
    /// A property in the project's text. <c>Value</c> null = it isn't there, and <c>Start</c> is where the first
    /// property group closes; else <c>Start</c>..<c>End</c> is the value. Conditions, several of them and
    /// $(Expressions) can't be edited.
    /// </summary>
    private static (string? Value, int Start, int End, bool CanEdit) Find(string project, string property)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(project, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return (null, -1, -1, false);
        }

        var groups = document.Root!.Elements().Where(element => element.Name.LocalName == "PropertyGroup").ToList();
        var all = document.Descendants().Where(element => element.Name.LocalName == property).ToList();
        if (all.Count == 0)
        {
            var group = groups.FirstOrDefault(group => !group.HasAttributes && group.HasElements);
            return (null, group is null ? -1 : EndTagAfter(project, group), -1, group is not null);
        }

        var element = all[0];
        if (all.Count > 1 || element.HasAttributes || element.HasElements || element.Parent is not { HasAttributes: false } parent
            || !groups.Contains(parent) || element.IsEmpty || element.Value.Contains('$')
            || element.Nodes().Any(node => node is not XText || node is XCData))
            return (element.Value.Trim(), -1, -1, false);

        var start = project.IndexOf('>', OffsetOf(project, element)) + 1;
        return (element.Value.Trim(), start, project.IndexOf('<', start), true);
    }

    /// <summary>Where the group's closing tag starts: the first one after its last child.</summary>
    private static int EndTagAfter(string project, XElement group)
        => project.IndexOf("</PropertyGroup", OffsetOf(project, group.Elements().Last()), StringComparison.Ordinal);

    private static int OffsetOf(string text, IXmlLineInfo position)
    {
        var offset = 0;
        for (var line = 1; line < position.LineNumber; line++)
            offset = text.IndexOf('\n', offset) + 1;
        return offset + position.LinePosition - 1;
    }

    private static (string? Name, string? Code)? ManifestVersion(string manifest)
    {
        try
        {
            var root = XDocument.Parse(manifest).Root!;
            var name = root.Attribute(AndroidNamespace + "versionName")?.Value;
            var code = root.Attribute(AndroidNamespace + "versionCode")?.Value;
            return string.IsNullOrEmpty(name) && string.IsNullOrEmpty(code) ? null : (name, code);
        }
        catch (XmlException)
        {
            return null;   // the build will say what's wrong with it
        }
    }

    private static async Task<(string Name, string Code, string Manifest)?> EvaluateAsync(string projectPath, PublishProfile profile,
        CancellationToken cancellation)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(projectPath)!,   // so its global.json picks the SDK
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        List<string> arguments = ["msbuild", projectPath, $"-getProperty:{NameProperty}", $"-getProperty:{CodeProperty}",
            "-getProperty:AndroidManifest", "-p:PublishProfile=" + profile.Name, "-p:Configuration=" + profile.Configuration];
        if (profile.TargetFramework is { } framework)
            arguments.Add("-p:TargetFramework=" + framework);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(cancellation);
            var error = process.StandardError.ReadToEndAsync(cancellation);
            await process.WaitForExitAsync(cancellation);
            await error;
            if (process.ExitCode != 0)
                return null;
            using var json = JsonDocument.Parse(await output);
            var properties = json.RootElement.GetProperty("Properties");
            string Get(string name) => properties.GetProperty(name).GetString() ?? "";
            return Get(CodeProperty).Length == 0 ? null : (Get(NameProperty), Get(CodeProperty), Get("AndroidManifest"));
        }
        catch (Exception ex) when (ex is JsonException or System.ComponentModel.Win32Exception or KeyNotFoundException)
        {
            return null;
        }
    }
}
