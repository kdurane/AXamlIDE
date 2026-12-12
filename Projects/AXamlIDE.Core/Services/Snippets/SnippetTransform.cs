using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace AXamlIDE.Services.Snippets;

/// <summary>
/// A snippet transform, VS Code's ${1/pattern/format/options} or ${TM_FILENAME/pattern/format/options}: the text of
/// field 1 (or the variable) with what <see cref="Pattern"/> matches replaced by <see cref="Format"/>. The pattern is
/// the snippet writer's own regular expression (that's what the syntax is), run by .NET's engine; options are g (every
/// match, else the first), i (ignore case) and m (multiline). The format is read here: $1 / ${1} put a group's text in,
/// ${1:/upcase}, /downcase, /capitalize, /camelcase and /pascalcase change its case, ${1:+if set}, ${1:-if not} (or
/// ${1:if not}) and ${1:?if set:if not} choose text by whether the group matched; \ takes the next character as it is.
/// </summary>
public sealed record SnippetTransform(string Pattern, string Format, string Options)
{
    /// <summary>"/pattern/format/options" (the part after the field's number or the variable's name), or null.</summary>
    public static SnippetTransform? Parse(string text)
    {
        if (!text.StartsWith('/'))
            return null;
        var patternEnd = NextSlash(text, 1, insideFormat: false);
        if (patternEnd < 0)
            return null;
        var formatEnd = NextSlash(text, patternEnd + 1, insideFormat: true);
        if (formatEnd < 0)
            return null;
        return new SnippetTransform(
            text[1..patternEnd].Replace("\\/", "/", StringComparison.Ordinal),   // \/ is a slash in the pattern; other escapes are the pattern's own
            text[(patternEnd + 1)..formatEnd],
            text[(formatEnd + 1)..]);
    }

    /// <summary><paramref name="input"/> transformed; unchanged when the pattern isn't a valid expression (or takes too long).</summary>
    public string Apply(string input)
    {
        var options = RegexOptions.None;
        if (Options.Contains('i'))
            options |= RegexOptions.IgnoreCase;
        if (Options.Contains('m'))
            options |= RegexOptions.Multiline;
        try
        {
            var expression = new Regex(Pattern, options, TimeSpan.FromMilliseconds(200));
            return Options.Contains('g')
                ? expression.Replace(input, match => Expand(match))
                : expression.Replace(input, match => Expand(match), 1);
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            return input;
        }
    }

    /// <summary>The format with the match's groups put in.</summary>
    private string Expand(Match match)
    {
        var result = new StringBuilder();
        var format = Format;
        for (var i = 0; i < format.Length; i++)
        {
            var c = format[i];
            if (c == '\\' && i + 1 < format.Length)
            {
                result.Append(format[++i]);
                continue;
            }
            if (c != '$' || i + 1 >= format.Length)
            {
                result.Append(c);
                continue;
            }

            if (char.IsAsciiDigit(format[i + 1]))
            {
                var end = i + 1;
                while (end < format.Length && char.IsAsciiDigit(format[end]))
                    end++;
                result.Append(Group(match, format[(i + 1)..end]));
                i = end - 1;
                continue;
            }
            if (format[i + 1] != '{' || Close(format, i + 1) is not (var close and > 0))
            {
                result.Append(c);
                continue;
            }

            var inner = format[(i + 2)..close];
            i = close;
            var digits = 0;
            while (digits < inner.Length && char.IsAsciiDigit(inner[digits]))
                digits++;
            if (digits == 0)
            {
                result.Append("${").Append(inner).Append('}');
                continue;
            }
            var group = Group(match, inner[..digits]);
            var rest = inner[digits..];
            result.Append(rest switch
            {
                "" => group,
                [':', '/', ..] => ChangeCase(group, rest[2..]),
                [':', '+', ..] => group.Length > 0 ? Unescape(rest[2..], "}") : "",
                [':', '-', ..] => group.Length > 0 ? group : Unescape(rest[2..], "}"),
                [':', '?', ..] => Choose(rest[2..], group.Length > 0),
                [':', ..] => group.Length > 0 ? group : Unescape(rest[1..], "}"),
                _ => group
            });
        }
        return result.ToString();
    }

    private static string Group(Match match, string number)
        => int.TryParse(number, out var index) && index < match.Groups.Count && match.Groups[index].Success ? match.Groups[index].Value : "";

    /// <summary>"if:else" (a \: is a colon in the text): the first part when the group matched, else the second.</summary>
    private static string Choose(string text, bool matched)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\')
                i++;
            else if (text[i] == ':')
                return Unescape(matched ? text[..i] : text[(i + 1)..], ":}");
        }
        return matched ? Unescape(text, ":}") : "";
    }

    private static string ChangeCase(string text, string how) => how switch
    {
        "upcase" => text.ToUpperInvariant(),
        "downcase" => text.ToLowerInvariant(),
        "capitalize" => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..],
        "pascalcase" => JoinWords(text, capitalizeFirst: true),
        "camelcase" => JoinWords(text, capitalizeFirst: false),
        _ => text
    };

    /// <summary>"my-file name" as "MyFileName" (or "myFileName"): words are runs of letters and digits.</summary>
    private static string JoinWords(string text, bool capitalizeFirst)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
                word.Append(c);
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }
        if (word.Length > 0)
            words.Add(word.ToString());

        var result = new StringBuilder();
        for (var n = 0; n < words.Count; n++)
        {
            var w = words[n];
            result.Append(n == 0 && !capitalizeFirst
                ? char.ToLowerInvariant(w[0]) + w[1..]
                : char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant());
        }
        return result.ToString();
    }

    /// <summary>The next '/' from <paramref name="start"/> that isn't escaped (nor, in a format, inside a ${...}).</summary>
    private static int NextSlash(string text, int start, bool insideFormat)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '\\':
                    i++;
                    break;
                case '$' when insideFormat && i + 1 < text.Length && text[i + 1] == '{':
                    depth++;
                    i++;
                    break;
                case '}' when insideFormat && depth > 0:
                    depth--;
                    break;
                case '/' when depth == 0:
                    return i;
            }
        }
        return -1;
    }

    /// <summary>The '}' closing the '{' at <paramref name="open"/> (escapes and nesting allowed), or -1.</summary>
    private static int Close(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '\\')
                i++;
            else if (text[i] == '{')
                depth++;
            else if (text[i] == '}' && --depth == 0)
                return i;
        }
        return -1;
    }

    /// <summary>The text with a \ before any of <paramref name="escaped"/> (or another \) dropped.</summary>
    private static string Unescape(string text, string escaped)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && (escaped.Contains(text[i + 1]) || text[i + 1] == '\\'))
                i++;
            result.Append(text[i]);
        }
        return result.ToString();
    }
}
