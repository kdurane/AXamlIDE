using System;
using System.Collections.Generic;
using System.Text;

namespace AXamlIDE.Services.Snippets;

/// <summary>A piece of a parsed snippet body.</summary>
public abstract record SnippetPart;

/// <summary>Plain text (may hold line breaks and tabs: the editor indents them like the line they're inserted on).</summary>
public sealed record SnippetText(string Text) : SnippetPart;

/// <summary>
/// A tab stop: $1, ${1:default}, ${1|one,two|} (the first choice). Every occurrence of one index is the same field:
/// the first is typed in, the others follow it; ${1/pattern/format/} follows it changed by <see cref="Transform"/>.
/// </summary>
public sealed record SnippetField(int Index, string Default, SnippetTransform? Transform = null) : SnippetPart;

/// <summary>$0: where the caret ends up when the fields are done.</summary>
public sealed record SnippetEnd : SnippetPart;

/// <summary>
/// A variable such as $TM_SELECTED_TEXT or ${TM_FILENAME_BASE:default}, filled in when inserted; with
/// ${TM_FILENAME/pattern/format/} its value changed by <see cref="Transform"/>.
/// </summary>
public sealed record SnippetVariable(string Name, string Default, SnippetTransform? Transform = null) : SnippetPart
{
    /// <summary>The variable's text: its value (else the default), transformed when it has a transform.</summary>
    public string Text(string? value) => Transform is { } transform ? transform.Apply(value ?? Default) : value ?? Default;
}

/// <summary>
/// Parses a snippet body in VS Code's syntax (the LSP snippet grammar): $1, ${1:text}, ${1|a,b|}, $0, $NAME,
/// ${NAME:default}, transforms ${1/pattern/format/options} and ${NAME/pattern/format/options}; \$, \} and \\ escape. A placeholder inside a placeholder becomes part of the outer default.
/// </summary>
public static class SnippetBody
{
    /// <param name="variables">Values for variables inside a field's default (${1:${TM_FILENAME_BASE}}); null = unknown.</param>
    public static IReadOnlyList<SnippetPart> Parse(string body, Func<string, string?>? variables = null)
    {
        var parts = new List<SnippetPart>();
        var text = new StringBuilder();
        var i = 0;
        while (i < body.Length)
        {
            var c = body[i];
            if (c == '\\' && i + 1 < body.Length && body[i + 1] is '$' or '}' or '\\')
            {
                text.Append(body[i + 1]);
                i += 2;
            }
            else if (c == '$' && TryParseDollar(body, ref i, variables) is { } part)
            {
                Flush();
                parts.Add(part);
            }
            else
            {
                text.Append(c);
                i++;
            }
        }
        Flush();
        return parts;

        void Flush()
        {
            if (text.Length == 0)
                return;
            parts.Add(new SnippetText(text.ToString()));
            text.Clear();
        }
    }

    /// <summary>
    /// A server's one-off snippet as plain text (fields at their defaults) and where the caret goes: at $0, else
    /// at the first field, else null (after the text). Roslyn's /// doc comment skeleton is one.
    /// </summary>
    public static (string Text, int? Caret) Flatten(string body)
    {
        var text = new StringBuilder();
        int? end = null, firstField = null;
        foreach (var part in Parse(body))
            switch (part)
            {
                case SnippetText plain: text.Append(plain.Text); break;
                case SnippetField field: firstField ??= text.Length; text.Append(field.Default); break;
                case SnippetVariable variable: text.Append(variable.Text(null)); break;
                case SnippetEnd: end ??= text.Length; break;
            }
        return (text.ToString(), end ?? firstField);
    }

    /// <summary>The body with every field at its default, variables from <paramref name="variables"/> (else their default).</summary>
    public static string Preview(string body, Func<string, string?>? variables = null)
    {
        var preview = new StringBuilder();
        foreach (var part in Parse(body, variables))
            preview.Append(part switch
            {
                SnippetText text => text.Text,
                SnippetField field => field.Default,
                SnippetVariable variable => variable.Text(variables?.Invoke(variable.Name)),
                _ => ""
            });
        return preview.ToString();
    }

    /// <summary>At a '$': a tab stop or variable (advancing <paramref name="i"/>), or null to keep it as text.</summary>
    private static SnippetPart? TryParseDollar(string body, ref int i, Func<string, string?>? variables)
    {
        var at = i + 1;
        if (at >= body.Length)
            return null;

        if (char.IsDigit(body[at]))
        {
            var end = at;
            while (end < body.Length && char.IsDigit(body[end]))
                end++;
            i = end;
            return Stop(int.Parse(body.AsSpan(at, end - at)), "");
        }
        if (IsNameStart(body[at]))
        {
            var end = at;
            while (end < body.Length && IsNameChar(body[end]))
                end++;
            i = end;
            return new SnippetVariable(body[at..end], "");
        }
        if (body[at] != '{' || at + 1 >= body.Length)
            return null;

        // ${...}: find the matching '}' (nested placeholders and escapes allowed).
        var close = MatchingBrace(body, at);
        if (close < 0)
            return null;
        var inner = body[(at + 1)..close];
        i = close + 1;

        var nameEnd = 0;
        if (char.IsDigit(inner[0]))
        {
            while (nameEnd < inner.Length && char.IsDigit(inner[nameEnd]))
                nameEnd++;
            var index = int.Parse(inner.AsSpan(0, nameEnd));
            var rest = inner[nameEnd..];
            if (rest.Length == 0)
                return Stop(index, "");
            if (rest[0] == ':')
                return Stop(index, Preview(rest[1..], variables));
            if (rest[0] == '|' && rest.EndsWith('|'))
                return Stop(index, rest[1..^1].Split(',')[0]);
            if (index > 0 && SnippetTransform.Parse(rest) is { } transform)
                return new SnippetField(index, "", transform);
            return Stop(index, "");
        }

        while (nameEnd < inner.Length && IsNameChar(inner[nameEnd]))
            nameEnd++;
        var name = inner[..nameEnd];
        if (name.Length == 0)
            return null;
        if (nameEnd < inner.Length && inner[nameEnd] == '/')
            return new SnippetVariable(name, "", SnippetTransform.Parse(inner[nameEnd..]));
        var fallback = nameEnd < inner.Length && inner[nameEnd] == ':' ? Preview(inner[(nameEnd + 1)..], variables) : "";
        return new SnippetVariable(name, fallback);
    }

    private static SnippetPart Stop(int index, string text) => index == 0 ? new SnippetEnd() : new SnippetField(index, text);

    private static int MatchingBrace(string body, int open)
    {
        var depth = 0;
        for (var i = open; i < body.Length; i++)
        {
            if (body[i] == '\\')
                i++;
            else if (body[i] == '{')
                depth++;
            else if (body[i] == '}' && --depth == 0)
                return i;
        }
        return -1;
    }

    private static bool IsNameStart(char c) => char.IsAsciiLetter(c) || c == '_';
    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
}
