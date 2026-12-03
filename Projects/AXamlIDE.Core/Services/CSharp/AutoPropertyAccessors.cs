using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AXamlIDE.Services.CSharp;

/// <summary>
/// Typing '{' after a property's name in a class (<c>public int? CompanyId {</c>) is most likely an auto-property: the
/// editor suggests <c>{ get; set; }</c> in faded text, which Tab takes (Editor/GhostTextController). Only when the code before the
/// '{' is plainly modifiers, a type and a name, and the '{' is straight inside a class, struct, record or interface
/// (not a method, so an object initializer or a block never gets it). A '{' on its own line under the name joins it.
/// </summary>
public static class AutoPropertyAccessors
{
    public const string Accessors = "{ get; set; }";

    private static readonly HashSet<string> Modifiers =
    [
        "public", "private", "protected", "internal", "static", "virtual", "override", "abstract", "sealed", "new",
        "required", "unsafe", "extern", "partial", "file"
    ];

    /// <summary>Keywords that are types, so they can come where the type does.</summary>
    private static readonly HashSet<string> BuiltInTypes =
    [
        "bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint", "nint", "nuint", "long", "ulong",
        "short", "ushort", "object", "string", "dynamic"
    ];

    /// <summary>Words that are never a property's type or name (keywords, and the contextual ones that start other things).</summary>
    private static readonly HashSet<string> NotNames =
    [
        "abstract", "as", "base", "break", "case", "catch", "checked", "class", "const", "continue", "default", "delegate",
        "do", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "for", "foreach", "goto", "if",
        "implicit", "in", "interface", "internal", "is", "lock", "namespace", "new", "null", "operator", "out",
        "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sealed", "sizeof",
        "stackalloc", "static", "struct", "switch", "this", "throw", "true", "try", "typeof", "unchecked", "unsafe",
        "using", "virtual", "void", "volatile", "while", "record", "get", "set", "init", "add", "remove", "var",
        "partial", "required", "file", "async", "await", "where", "extension"
    ];

    private static readonly HashSet<string> TypeKeywords = ["class", "struct", "interface", "record"];

    /// <summary>
    /// The edit that turns the '{' just typed at <paramref name="brace"/> into <c>{ get; set; }</c>, and where the
    /// caret goes after it; null when it isn't a property. The edit takes the space before the '{' (and the line
    /// break, for a '{' under the name) and anything left on the line after it (an auto-closed '}').
    /// </summary>
    public static (TextEdit Edit, int Caret)? ExpandAfterBrace(string text, int brace)
    {
        if (brace < 0 || brace >= text.Length || text[brace] != '{')
            return null;

        // The rest of the line: nothing, or only the '}' brace completion just added.
        var lineEnd = brace + 1;
        while (lineEnd < text.Length && text[lineEnd] is not ('\n' or '\r'))
            lineEnd++;
        var rest = text[(brace + 1)..lineEnd].Trim();
        if (rest is not ("" or "}"))
            return null;

        if (Scan(text, brace) is not { } scan
            || !IsTypeHeader(scan.Enclosing)
            || !IsPropertyHeader(scan.Header))
            return null;

        // Only whitespace between the name and the '{' (no comment: "X // note\n{" mustn't pull the '{' into it).
        var nameEnd = scan.LastCode + 1;
        for (var i = nameEnd; i < brace; i++)
            if (!char.IsWhiteSpace(text[i]))
                return null;

        var replacement = " " + Accessors;
        return (new TextEdit(nameEnd, lineEnd - nameEnd, replacement), nameEnd + replacement.Length);
    }

    private sealed record ScanResult(string Header, string Enclosing, int LastCode);

    /// <summary>
    /// Reads the code up to <paramref name="brace"/>, skipping comments, strings and # lines: the code since the last
    /// ';', '{' or '}' (what the brace belongs to), the same for the innermost '{' still open there, and the offset of
    /// the last code character before the brace. Null when the brace is in a comment or string.
    /// </summary>
    private static ScanResult? Scan(string text, int brace)
    {
        var open = new Stack<string>();
        var header = new StringBuilder();
        var lastCode = -1;
        var lineStart = true;
        for (var i = 0; i < brace; i++)
        {
            var c = text[i];
            if (c == '\n')
            {
                lineStart = true;
                header.Append(' ');
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                header.Append(' ');
                continue;
            }
            if (c == '#' && lineStart)
            {
                while (i + 1 < text.Length && text[i + 1] != '\n')
                    i++;
                continue;
            }
            lineStart = false;

            switch (c)
            {
                case '/' when i + 1 < text.Length && text[i + 1] == '/':
                    while (i + 1 < text.Length && text[i + 1] != '\n')
                        i++;
                    header.Append(' ');
                    if (i >= brace)
                        return null;
                    continue;
                case '/' when i + 1 < text.Length && text[i + 1] == '*':
                    var end = text.IndexOf("*/", i + 2, System.StringComparison.Ordinal);
                    i = end < 0 ? text.Length : end + 1;
                    header.Append(' ');
                    if (i >= brace)
                        return null;
                    continue;
                case '"':
                    i = FileScopedNamespace.SkipString(text, i);
                    if (i >= brace)
                        return null;
                    header.Append("\"\"");
                    lastCode = i;
                    continue;
                case '\'':
                    var close = FileScopedNamespace.SkipCharacter(text, i);
                    if (close >= brace)
                        return null;
                    header.Append(text, i, close - i + 1);
                    lastCode = close;
                    i = close;
                    continue;
                case '{':
                    open.Push(header.ToString());
                    header.Clear();
                    lastCode = i;
                    continue;
                case '}':
                    if (open.Count > 0)
                        open.Pop();
                    header.Clear();
                    lastCode = i;
                    continue;
                case ';':
                    header.Clear();
                    lastCode = i;
                    continue;
            }
            header.Append(c);
            lastCode = i;
        }
        return lastCode < 0 ? null : new ScanResult(header.ToString(), open.Count > 0 ? open.Peek() : "", lastCode);
    }

    /// <summary>A class, struct, record or interface declaration: one of those words before any '(' (a record's
    /// parameters; a method's "where T : class" comes after its own).</summary>
    private static bool IsTypeHeader(string header)
    {
        foreach (var token in Tokens(StripAttributes(header)))
        {
            if (token.Contains('('))
                return false;
            if (TypeKeywords.Contains(token))
                return true;
        }
        return false;
    }

    /// <summary>Attributes, modifiers, a type and a name: <c>[Required] public List&lt;int&gt;? Ids</c>.</summary>
    private static bool IsPropertyHeader(string header)
    {
        var tokens = Tokens(StripAttributes(header));
        if (tokens.Count < 2)
            return false;

        var name = tokens[^1];
        var type = tokens[^2];
        return tokens.Take(tokens.Count - 2).All(Modifiers.Contains)
               && IsName(name)
               && IsType(type);
    }

    /// <summary>A name, or an explicit interface member (<c>IFoo.Bar</c>, <c>IList&lt;T&gt;.Count</c>).</summary>
    private static bool IsName(string token)
    {
        var dot = token.LastIndexOf('.');
        if (dot >= 0 && !IsType(token[..dot]))
            return false;
        return IsIdentifier(token[(dot + 1)..]);
    }

    private static bool IsIdentifier(string word)
    {
        var bare = word.StartsWith('@') ? word[1..] : word;
        return bare.Length > 0
               && (char.IsLetter(bare[0]) || bare[0] == '_')
               && bare.All(ch => char.IsLetterOrDigit(ch) || ch == '_')
               && (word.StartsWith('@') || !NotNames.Contains(bare));
    }

    /// <summary>
    /// A type as written: names and built-in types, with generic arguments, '.', '?', '[]', '*' and tuples. Loose
    /// inside the brackets; what matters is that it isn't a keyword that starts something else.
    /// </summary>
    private static bool IsType(string token)
    {
        if (token.Length == 0 || token.Any(ch => ch is '=' or ';' or '"' or '\'' or '{' or '}'))
            return false;
        if (token[0] == '(')
            return token.TrimEnd('?', '[', ']', '*').EndsWith(')');   // a tuple

        // The leading name (before any '<', '.', '?', '[' or '*'): an identifier or a built-in type.
        var end = 0;
        while (end < token.Length && (char.IsLetterOrDigit(token[end]) || token[end] is '_' or '@'))
            end++;
        var head = token[..end];
        if (head.Length == 0 || (!BuiltInTypes.Contains(head) && !IsIdentifier(head)))
            return false;
        // What follows the name is only a type's punctuation (and more names, in generic arguments).
        return token[end..].All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '@' or '<' or '>' or ',' or '.' or '?' or '[' or ']' or '*' or '(' or ')' or ' ' or ':');
    }

    /// <summary>The header without its leading attributes ("[Required] [MaxLength(5)] public ...").</summary>
    private static string StripAttributes(string header)
    {
        var s = header.TrimStart();
        while (s.StartsWith('['))
        {
            var depth = 0;
            var i = 0;
            for (; i < s.Length; i++)
            {
                if (s[i] == '[') depth++;
                else if (s[i] == ']' && --depth == 0) break;
            }
            if (i >= s.Length)
                return s;   // unclosed: leave it to fail as a header
            s = s[(i + 1)..].TrimStart();
        }
        return s;
    }

    /// <summary>Splits on spaces outside brackets, so "Dictionary&lt;string, int&gt;" and "(int A, int B)" stay one token.
    /// A '?' or '[]' after a space ("int ?") joins the token before it.</summary>
    private static List<string> Tokens(string code)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var depth = 0;
        foreach (var ch in code)
        {
            if (ch == ' ' && depth == 0)
            {
                if (current.Length > 0)
                    tokens.Add(current.ToString());
                current.Clear();
                continue;
            }
            if (depth == 0 && current.Length == 0 && ch is '?' or '[' && tokens.Count > 0)
            {
                current.Append(tokens[^1]);
                tokens.RemoveAt(tokens.Count - 1);
            }
            current.Append(ch);

            if (ch is '<' or '(' or '[') depth++;
            else if (ch is '>' or ')' or ']' && depth > 0) depth--;
        }
        if (current.Length > 0)
            tokens.Add(current.ToString());
        return tokens;
    }
}
