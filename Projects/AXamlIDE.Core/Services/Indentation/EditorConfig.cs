using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace AXamlIDE.Services.Indentation;

/// <summary>
/// One .editorconfig file (https://editorconfig.org): whether it's the root, and its sections in file order, each a
/// glob and the properties it sets. Keys and the values of the standard properties are lower-cased, as the spec says
/// they're case-insensitive; other values are kept as written.
/// </summary>
public sealed class EditorConfigFile
{
    public sealed record Section(string Glob, IReadOnlyList<KeyValuePair<string, string>> Properties);

    public const string FileName = ".editorconfig";

    /// <summary>"root = true" before the first section: files further up aren't read.</summary>
    public bool IsRoot { get; private init; }

    public IReadOnlyList<Section> Sections { get; private init; } = [];

    private static readonly HashSet<string> _standardKeys =
    [
        "indent_style", "indent_size", "tab_width", "end_of_line", "charset", "trim_trailing_whitespace", "insert_final_newline", "root"
    ];

    public static EditorConfigFile Parse(string text)
    {
        var isRoot = false;
        var sections = new List<Section>();
        string? glob = null;
        List<KeyValuePair<string, string>>? properties = null;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
                continue;

            if (line[0] == '[')
            {
                var close = line.LastIndexOf(']');
                if (close <= 0)
                    continue;   // not a header the spec knows: skip the line, as the reference parser does
                if (glob is not null)
                    sections.Add(new Section(glob, properties!));
                glob = line[1..close];
                properties = [];
                continue;
            }

            var equals = line.IndexOf('=');
            if (equals <= 0)
                continue;
            var key = line[..equals].Trim().ToLowerInvariant();
            var value = line[(equals + 1)..].Trim();
            if (_standardKeys.Contains(key))
                value = value.ToLowerInvariant();

            if (glob is null)
            {
                if (key == "root")
                    isRoot = value == "true";
            }
            else
                properties!.Add(new(key, value));
        }
        if (glob is not null)
            sections.Add(new Section(glob, properties!));

        return new EditorConfigFile { IsRoot = isRoot, Sections = sections };
    }

    /// <summary>
    /// Whether a section's glob takes in <paramref name="relativePath"/> (from the .editorconfig's folder, '/'
    /// separators). A glob without a '/' matches the file name in any folder below; one with a '/' is from the
    /// .editorconfig's folder. * is anything but '/', ** anything, ? one character, [abc] [!abc] [a-z] one of (or not
    /// one of) them, {a,b} either, {1..9} a whole number in the range, \ takes the next character as it is.
    /// </summary>
    public static bool GlobMatches(string glob, string relativePath)
    {
        if (glob.StartsWith('/'))
            glob = glob[1..];
        else if (!glob.Contains('/'))
            glob = "**/" + glob;
        // "**/x" also matches "x" at the top: the folder part can be empty.
        return Match(glob, 0, relativePath, 0)
            || (glob.StartsWith("**/", StringComparison.Ordinal) && Match(glob, 3, relativePath, 0));
    }

    private static bool Match(string pattern, int p, string text, int t)
    {
        while (p < pattern.Length)
        {
            var c = pattern[p];
            switch (c)
            {
                case '*':
                {
                    var any = p + 1 < pattern.Length && pattern[p + 1] == '*';
                    var next = p + (any ? 2 : 1);
                    // "a/**/b" also matches "a/b".
                    if (any && next < pattern.Length && pattern[next] == '/' && p > 0 && pattern[p - 1] == '/'
                        && Match(pattern, next + 1, text, t))
                        return true;
                    for (var end = t; end <= text.Length; end++)
                    {
                        if (Match(pattern, next, text, end))
                            return true;
                        if (end < text.Length && !any && text[end] == '/')
                            return false;
                    }
                    return false;
                }
                case '?':
                    if (t >= text.Length || text[t] == '/')
                        return false;
                    p++;
                    t++;
                    continue;
                case '[':
                {
                    var close = ClassEnd(pattern, p);
                    if (close < 0)
                        goto default;   // no ']': a literal '['
                    if (t >= text.Length || text[t] == '/' || !InClass(pattern, p + 1, close, text[t]))
                        return false;
                    p = close + 1;
                    t++;
                    continue;
                }
                case '{':
                {
                    var close = BraceEnd(pattern, p);
                    if (close < 0)
                        goto default;
                    var inside = pattern[(p + 1)..close];
                    var rest = pattern[(close + 1)..];
                    if (NumberRange(inside) is var (low, high))
                    {
                        var end = t;
                        if (end < text.Length && text[end] == '-')
                            end++;
                        while (end < text.Length && char.IsAsciiDigit(text[end]))
                            end++;
                        for (var stop = end; stop > t; stop--)
                        {
                            if (int.TryParse(text.AsSpan(t, stop - t), out var number) && number >= low && number <= high
                                && Match(rest, 0, text, stop))
                                return true;
                        }
                        return false;
                    }
                    var alternatives = SplitAlternatives(inside);
                    if (alternatives.Count < 2)
                        goto default;   // "{x}": literal braces, as the spec says
                    foreach (var alternative in alternatives)
                    {
                        if (Match(alternative + rest, 0, text, t))
                            return true;
                    }
                    return false;
                }
                case '\\' when p + 1 < pattern.Length:
                    if (t >= text.Length || text[t] != pattern[p + 1])
                        return false;
                    p += 2;
                    t++;
                    continue;
                default:
                    if (t >= text.Length || text[t] != c)
                        return false;
                    p++;
                    t++;
                    continue;
            }
        }
        return t == text.Length;
    }

    /// <summary>The ']' closing the class that opens at <paramref name="open"/>, or -1.</summary>
    private static int ClassEnd(string pattern, int open)
    {
        var i = open + 1;
        if (i < pattern.Length && pattern[i] == '!')
            i++;
        if (i < pattern.Length && pattern[i] == ']')
            i++;   // "[]a]": a leading ']' is one of the characters
        for (; i < pattern.Length; i++)
        {
            if (pattern[i] == '\\')
                i++;
            else if (pattern[i] == ']')
                return i;
            else if (pattern[i] == '/')
                return -1;   // a class can't take in a folder separator: the '[' is literal
        }
        return -1;
    }

    private static bool InClass(string pattern, int start, int close, char c)
    {
        var negate = pattern[start] == '!';
        if (negate)
            start++;
        var found = false;
        for (var i = start; i < close; i++)
        {
            var first = pattern[i] == '\\' && i + 1 < close ? pattern[++i] : pattern[i];
            if (i + 2 < close && pattern[i + 1] == '-')
            {
                var last = pattern[i + 2] == '\\' && i + 3 < close ? pattern[i + 3] : pattern[i + 2];
                found |= c >= first && c <= last;
                i += pattern[i + 2] == '\\' ? 3 : 2;
            }
            else
                found |= c == first;
        }
        return found != negate;
    }

    /// <summary>The '}' closing the brace at <paramref name="open"/> (nesting counted), or -1.</summary>
    private static int BraceEnd(string pattern, int open)
    {
        var depth = 0;
        for (var i = open; i < pattern.Length; i++)
        {
            switch (pattern[i])
            {
                case '\\':
                    i++;
                    break;
                case '{':
                    depth++;
                    break;
                case '}' when --depth == 0:
                    return i;
            }
        }
        return -1;
    }

    /// <summary>"a,b{c,d},e" split on the commas that aren't inside nested braces.</summary>
    private static List<string> SplitAlternatives(string inside)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < inside.Length; i++)
        {
            switch (inside[i])
            {
                case '\\':
                    i++;
                    break;
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;
                    break;
                case ',' when depth == 0:
                    parts.Add(inside[start..i]);
                    start = i + 1;
                    break;
            }
        }
        parts.Add(inside[start..]);
        return parts;
    }

    /// <summary>"3..12" or "-5..5" as its two ends, else null.</summary>
    private static (int Low, int High)? NumberRange(string inside)
    {
        var dots = inside.IndexOf("..", StringComparison.Ordinal);
        if (dots <= 0
            || !int.TryParse(inside.AsSpan(0, dots), out var low)
            || !int.TryParse(inside.AsSpan(dots + 2), out var high))
            return null;
        return low <= high ? (low, high) : (high, low);
    }
}

/// <summary>
/// The .editorconfig properties for a file: every .editorconfig from the file's folder up to the first with
/// "root = true" (or the drive root), the nearer file and the later section winning. Files are read again when they
/// change on disk. Thread-safe.
/// </summary>
public sealed class EditorConfigReader
{
    private readonly Dictionary<string, (DateTime Stamp, EditorConfigFile File)> _files = [with(StringComparer.Ordinal)];
    private readonly Lock _lock = new();

    /// <summary>The properties that apply to <paramref name="filePath"/> ("unset" ones left out). Empty without any .editorconfig.</summary>
    public IReadOnlyDictionary<string, string> PropertiesFor(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        var chain = new List<(string Folder, EditorConfigFile File)>();
        for (var folder = Path.GetDirectoryName(fullPath); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (Read(Path.Combine(folder, EditorConfigFile.FileName)) is not { } file)
                continue;
            chain.Add((folder, file));
            if (file.IsRoot)
                break;
        }

        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = chain.Count - 1; i >= 0; i--)   // furthest first, so nearer files win
        {
            var (folder, file) = chain[i];
            var relative = Path.GetRelativePath(folder, fullPath).Replace(Path.DirectorySeparatorChar, '/');
            foreach (var section in file.Sections)
            {
                if (!EditorConfigFile.GlobMatches(section.Glob, relative))
                    continue;
                foreach (var (key, value) in section.Properties)
                {
                    if (value == "unset")
                        properties.Remove(key);
                    else
                        properties[key] = value;
                }
            }
        }
        return properties;
    }

    private EditorConfigFile? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var stamp = File.GetLastWriteTimeUtc(path);
            lock (_lock)
            {
                if (_files.TryGetValue(path, out var cached) && cached.Stamp == stamp)
                    return cached.File;
            }
            var file = EditorConfigFile.Parse(File.ReadAllText(path));
            lock (_lock)
                _files[path] = (stamp, file);
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
