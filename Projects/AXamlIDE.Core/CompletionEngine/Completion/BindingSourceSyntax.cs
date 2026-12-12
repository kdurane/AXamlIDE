using System;
using System.Collections.Generic;
using System.Globalization;

namespace AXamlIDE.CompletionEngine.Completion;

/// <summary>
/// Where a binding's path starts when it isn't the data context, written the way a binding path itself can say it
/// (so the path walker follows it like any other path): ElementName=box is "#box", RelativeSource Self is "$self",
/// RelativeSource AncestorType=Window is "$parent[Window]" (AncestorLevel=2 makes it "$parent[Window;1]", Avalonia's
/// count from 0), TemplatedParent is "$templatedParent". Text only.
/// </summary>
public static class BindingSourceSyntax
{
    /// <summary>The source "$none": a RelativeSource that can't be followed (PreviousData): nothing resolves.</summary>
    public const string Unknown = "$none";

    /// <summary>The source among a binding's arguments ("Path=Name", "ElementName=box", ...), or null: the data context.</summary>
    public static string? SourceOf(IEnumerable<string> arguments)
    {
        foreach (var argument in arguments)
        {
            if (NamedValue(argument, "ElementName") is { Length: > 0 } name)
                return "#" + name;
            if (NamedValue(argument, "RelativeSource") is { Length: > 0 } relative)
                return RelativeSource(relative);
        }
        return null;
    }

    /// <summary>
    /// The source of the {Binding ...} whose arguments <paramref name="offset"/> is among (its path, usually), or
    /// null when it starts at the data context or the offset isn't in a binding.
    /// </summary>
    public static string? SourceAt(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        if (ExtensionStart(text, offset) is not { } open)
            return null;
        var nameStart = open + 1;
        while (nameStart < text.Length && text[nameStart] == ' ')
            nameStart++;
        var nameEnd = nameStart;
        while (nameEnd < text.Length && (char.IsLetterOrDigit(text[nameEnd]) || text[nameEnd] is ':' or '_'))
            nameEnd++;
        var name = text[nameStart..nameEnd];
        var colon = name.IndexOf(':');
        if ((colon < 0 ? name : name[(colon + 1)..]) is not ("Binding" or "CompiledBinding" or "ReflectionBinding"))
            return null;
        return SourceOf(Arguments(text, nameEnd));
    }

    /// <summary>The '{' of the innermost markup extension around the offset, within the same attribute value.</summary>
    public static int? ExtensionStart(string text, int offset)
    {
        var depth = 0;
        for (var i = offset - 1; i >= 0; i--)
        {
            switch (text[i])
            {
                case '}':
                    depth++;
                    break;
                case '{' when depth == 0:
                    return i;
                case '{':
                    depth--;
                    break;
                case '"' or '\'' or '<' or '>' or '\n':
                    return null;
            }
        }
        return null;
    }

    /// <summary>A markup extension's top-level arguments from just after its name to its closing '}' (or the quote).</summary>
    public static List<string> Arguments(string text, int start)
    {
        var arguments = new List<string>();
        var depth = 0;
        var argumentStart = start;
        for (var i = start; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : '}';
            if (c is '{' or '[' or '(')
                depth++;
            else if (c is ']' or ')')
                depth--;
            else if (c == '}' && depth > 0)
                depth--;
            else if ((c == ',' || c == '}' || c is '"' or '\'') && depth == 0)
            {
                arguments.Add(text[argumentStart..i]);
                if (c != ',')
                    break;
                argumentStart = i + 1;
            }
        }
        return arguments;
    }

    /// <summary>"Name=value" in one argument: the value, when the name is <paramref name="name"/>.</summary>
    private static string? NamedValue(string argument, string name)
    {
        var equals = argument.IndexOf('=');
        return equals > 0 && argument[..equals].Trim() == name ? argument[(equals + 1)..].Trim() : null;
    }

    /// <summary>"{RelativeSource AncestorType={x:Type Window}, AncestorLevel=2}" as a path start.</summary>
    private static string RelativeSource(string value)
    {
        if (!value.StartsWith('{') || !value.EndsWith('}'))
            return Unknown;
        var inner = value[1..^1].Trim();
        var nameEnd = 0;
        while (nameEnd < inner.Length && !char.IsWhiteSpace(inner[nameEnd]) && inner[nameEnd] != ',')
            nameEnd++;
        var name = inner[..nameEnd];
        if (name != "RelativeSource" && !name.EndsWith(":RelativeSource", StringComparison.Ordinal))
            return Unknown;

        string? mode = null, ancestorType = null;
        var level = 1;
        foreach (var raw in Arguments(inner, nameEnd))
        {
            var argument = raw.Trim();
            if (argument.Length == 0)
                continue;
            if (NamedValue(argument, "Mode") is { } namedMode)
                mode = namedMode;
            else if (NamedValue(argument, "AncestorType") is { } type)
                ancestorType = TypeName(type);
            else if (NamedValue(argument, "AncestorLevel") is { } levelText)
                level = int.TryParse(levelText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : 1;
            else if (!argument.Contains('='))
                mode = argument;   // the positional mode: {RelativeSource Self}
        }

        return mode switch
        {
            "Self" => "$self",
            "TemplatedParent" => "$templatedParent",
            null or "FindAncestor" when ancestorType is { Length: > 0 } => level > 1 ? $"$parent[{ancestorType};{level - 1}]" : $"$parent[{ancestorType}]",
            _ => Unknown
        };
    }

    /// <summary>"{x:Type local:Foo}" or "local:Foo" as "local:Foo".</summary>
    private static string TypeName(string value)
    {
        value = value.Trim();
        if (!value.StartsWith('{') || !value.EndsWith('}'))
            return value;
        var inner = value[1..^1].Trim();
        var space = inner.IndexOf(' ');
        if (space < 0)
            return "";
        var extension = inner[..space];
        if (extension != "x:Type" && extension != "Type")
            return "";
        var rest = inner[(space + 1)..].Trim();
        return NamedValue(rest, "TypeName") ?? rest;
    }
}
