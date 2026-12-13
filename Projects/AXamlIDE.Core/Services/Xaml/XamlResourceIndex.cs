using System;
using System.Collections.Generic;
using System.Linq;
using AXamlIDE.Services.ColorValues;

namespace AXamlIDE.Services.Xaml;

/// <summary>
/// A resource an AXAML file defines with x:Key.
/// </summary>
/// <param name="Kind">What it is, as written: "SolidColorBrush", "Color", "x:Double", "ControlTheme"...</param>
/// <param name="Value">What it's set to, short: "#FF2D2D30", "12", "{StaticResource Accent}"; null when it's more than a value.</param>
/// <param name="Color">For a colour or a solid brush, its colour (following {StaticResource} to another one in the index).</param>
/// <param name="Theme">Inside a ThemeDictionaries entry: its x:Key ("Dark", "Light", "Default"); else null.</param>
/// <param name="Offset">Where its element starts, for Go to Definition.</param>
public sealed record XamlResource(string Key, string Kind, string? Value, ArgbColor? Color, string? Theme, string Path, int Line, int Offset)
{
    public bool IsBrush => Kind.EndsWith("Brush", StringComparison.Ordinal);
    public bool IsColor => Kind is "Color" or "x:Color";

    /// <summary>For a geometry (an icon: StreamGeometry, PathGeometry), its path data, to draw it; else null.</summary>
    public string? PathData { get; init; }
    public bool IsGeometry => PathData is not null;
}

/// <summary>
/// The resources AXAML files define (for the Resources panel and the hard-coded colour quick fix), and how often each
/// key is used across the project's AXAML and C#: {StaticResource Key}, {DynamicResource Key}, ResourceKey=Key,
/// Theme="{...}", and "Key" in C# (FindResource, this["Key"]). Read from the text, so unsaved changes count.
/// </summary>
public static class XamlResourceIndex
{
    /// <summary>The x:Key resources in one file.</summary>
    public static IReadOnlyList<XamlResource> Read(string path, string text)
    {
        var lines = LineStarts(text);
        var found = new List<XamlResource>();
        foreach (var element in XamlElementTree.Parse(text).SelectMany(root => root.DescendantsAndSelf()))
        {
            if (element.Attribute("x:Key") is not { Value: { Length: > 0 } key } || IsInsideSetter(element)
                || element.LocalName is "ResourceDictionary" && element.Parent?.LocalName.EndsWith("ThemeDictionaries", StringComparison.Ordinal) == true)
                continue;
            // A geometry's path data is drawn (the Resources panel's icons), not shown as text.
            var pathData = element.LocalName is "StreamGeometry" or "PathGeometry" or "Geometry"
                ? element.Attribute("Data")?.Value?.Trim() ?? Content(text, element)
                : null;
            var value = pathData is null ? ValueOf(text, element) : null;
            found.Add(new XamlResource(key, element.Name, value, ColorOf(element, value), ThemeOf(element), path,
                LineOf(lines, element.Start), element.Start) { PathData = pathData is { Length: > 0 } ? pathData : null });
        }
        return found;
    }

    /// <summary>
    /// Follow {StaticResource X} / {DynamicResource X} between resources, so a brush made from a Color resource has
    /// that colour too. Resources in the same theme are preferred.
    /// </summary>
    public static IReadOnlyList<XamlResource> ResolveColors(IReadOnlyList<XamlResource> resources)
    {
        var byKey = resources.ToLookup(r => r.Key, StringComparer.Ordinal);
        return [.. resources.Select(resource => resource.Color is null && ReferencedKey(resource.Value) is { } target
            ? resource with { Color = Follow(byKey, target, resource.Theme, depth: 0) }
            : resource)];
    }

    private static ArgbColor? Follow(ILookup<string, XamlResource> byKey, string key, string? theme, int depth)
    {
        if (depth > 8)
            return null;   // a loop
        var candidates = byKey[key].ToList();
        var target = candidates.FirstOrDefault(c => c.Theme == theme) ?? candidates.FirstOrDefault();
        if (target is null)
            return null;
        return target.Color ?? (ReferencedKey(target.Value) is { } next ? Follow(byKey, next, theme, depth + 1) : null);
    }

    /// <summary>"Accent" from "{StaticResource Accent}" or "{DynamicResource Accent}".</summary>
    public static string? ReferencedKey(string? value)
    {
        if (value is null)
            return null;
        var trimmed = value.Trim();
        foreach (var prefix in new[] { "{StaticResource", "{DynamicResource" })
            if (trimmed.StartsWith(prefix, StringComparison.Ordinal) && trimmed.EndsWith('}'))
            {
                var key = trimmed[prefix.Length..^1].Trim();
                if (key.StartsWith("ResourceKey=", StringComparison.Ordinal))
                    key = key["ResourceKey=".Length..].Trim();
                return key.Length > 0 ? key : null;
            }
        return null;
    }

    /// <summary>
    /// How many times each key is used in the given files, not counting its own x:Key="..." definition. A key is a
    /// whole word (letters, digits, '_' and '.' around it end it), so "Accent" isn't counted in "AccentBrush".
    /// </summary>
    public static Dictionary<string, int> CountUses(IEnumerable<string> keys, IEnumerable<string> texts)
    {
        var counts = keys.Distinct(StringComparer.Ordinal).ToDictionary(key => key, _ => 0, StringComparer.Ordinal);
        if (counts.Count == 0)
            return counts;
        foreach (var text in texts)
        {
            var i = 0;
            while (i < text.Length)
            {
                if (!IsWordChar(text[i]) || (i > 0 && IsWordChar(text[i - 1])))
                {
                    i++;
                    continue;
                }
                var start = i;
                while (i < text.Length && IsWordChar(text[i]))
                    i++;
                var word = text[start..i];
                if (counts.TryGetValue(word, out var count) && !IsKeyDefinition(text, start))
                    counts[word] = count + 1;
            }
        }
        return counts;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '.';

    /// <summary>The word at <paramref name="start"/> is the value of an x:Key="..." (its own definition).</summary>
    private static bool IsKeyDefinition(string text, int start)
    {
        var i = start - 1;
        if (i < 0 || text[i] is not ('"' or '\''))
            return false;
        i--;
        while (i >= 0 && char.IsWhiteSpace(text[i]))
            i--;
        if (i < 0 || text[i] != '=')
            return false;
        i--;
        while (i >= 0 && char.IsWhiteSpace(text[i]))
            i--;
        return i >= 3 && text.AsSpan(i - 3, 4).SequenceEqual(":Key");
    }

    private static bool IsInsideSetter(XamlElement element)
        => element.Ancestors().Any(a => a.LocalName == "Setter");

    private static string? ThemeOf(XamlElement element)
    {
        foreach (var ancestor in element.Ancestors())
            if (ancestor.LocalName == "ResourceDictionary" && ancestor.Parent?.LocalName.EndsWith("ThemeDictionaries", StringComparison.Ordinal) == true)
                return ancestor.Attribute("x:Key")?.Value;
        return null;
    }

    /// <summary>A short value: the Color of a SolidColorBrush, the text of &lt;Color&gt;#fff&lt;/Color&gt;, a {StaticResource}.</summary>
    private static string? ValueOf(string text, XamlElement element)
    {
        foreach (var name in new[] { "Color", "Value", "Source" })
            if (element.Attribute(name)?.Value is { } attribute)
                return attribute.Trim();
        return Content(text, element) is { Length: <= 120 } content ? content : null;
    }

    /// <summary>The text between the element's tags (&lt;Color&gt;#fff&lt;/Color&gt;), trimmed; null when it has elements or none.</summary>
    private static string? Content(string text, XamlElement element)
    {
        if (element.IsSelfClosing || element.Children.Count > 0)
            return null;
        var close = element.End - 1;
        while (close > element.StartTagEnd && text[close] != '<')
            close--;
        if (close <= element.StartTagEnd)
            return null;
        var content = text[element.StartTagEnd..close].Trim();
        return content.Length > 0 ? content : null;
    }

    private static ArgbColor? ColorOf(XamlElement element, string? value)
    {
        var kind = element.LocalName;
        if (value is null || !(kind is "Color" or "SolidColorBrush" || element.Name == "x:Color"))
            return null;
        if (value.StartsWith('#'))
            return ColorLiterals.TryParseHex(value, out var hex) ? hex : null;
        return NamedColors.TryGet(value, out var named) ? named : null;
    }

    private static List<int> LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
            if (text[i] == '\n')
                starts.Add(i + 1);
        return starts;
    }

    private static int LineOf(List<int> starts, int offset)
    {
        var line = starts.BinarySearch(offset);
        return (line < 0 ? ~line - 1 : line) + 1;
    }
}
