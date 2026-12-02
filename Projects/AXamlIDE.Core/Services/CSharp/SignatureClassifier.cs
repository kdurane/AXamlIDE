using System;
using System.Collections.Generic;

namespace AXamlIDE.Services.CSharp;

/// <summary>What a piece of a signature is, for its colour (named like the semantic token types they take colours from).</summary>
public enum SignatureKind
{
    Plain,
    Keyword,
    String,
    Number,
    Namespace,
    Class,
    Interface,
    TypeParameter,
    Method,
    Property,
    Parameter,
    Variable
}

/// <summary>A run of a signature: where it starts, how long it is, and what it is.</summary>
public readonly record struct SignatureSpan(int Start, int Length, SignatureKind Kind);

/// <summary>
/// Colours a C# signature on its own, the way VS and Rider colour Quick Info: the hover's
/// <c>void Foo.Bar(int count)</c>, a completion item's detail, a parameter-info label, the XAML engine's
/// <c>Avalonia.Controls.Button.Content : System.Object</c>. There's no syntax tree for these (they're not code a
/// grammar can read), so names are told apart by where they stand:
///
///   - <c>A.B.C.Name(</c>: Name is a method, C its type, A.B the namespace.
///   - <c>A.B.Name</c> followed by a name, <c>[</c>, <c>?</c>, inside <c>&lt;...&gt;</c> or after <c>:</c> or <c>class</c>: a type.
///   - <c>Foo.Name</c> otherwise: a property (or field) of Foo.
///   - a lone lowercase name after a type inside <c>(...)</c>: a parameter; elsewhere a local.
///   - <c>IName</c> types are interfaces, <c>T</c> / <c>TName</c> type parameters.
///   - A leading <c>(local variable)</c>-style label stays plain.
/// </summary>
public static class SignatureClassifier
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "async", "await", "base", "bool", "byte", "char", "checked", "class", "const", "decimal",
        "default", "delegate", "double", "dynamic", "enum", "event", "explicit", "extern", "false", "file", "fixed",
        "float", "get", "implicit", "in", "init", "int", "interface", "internal", "is", "long", "managed", "nint",
        "notnull", "nuint", "null", "object", "operator", "out", "override", "params", "partial", "private",
        "protected", "public", "readonly", "record", "ref", "required", "sbyte", "scoped", "sealed", "set", "short",
        "static", "string", "struct", "this", "true", "uint", "ulong", "unchecked", "unmanaged", "unsafe", "ushort",
        "var", "virtual", "void", "volatile", "where", "namespace", "new", "add", "remove", "allows",
    };

    private static readonly HashSet<string> TypeDeclarations = new(StringComparer.Ordinal)
    {
        "class", "struct", "interface", "enum", "record", "new"
    };

    private enum TokenType { Name, Keyword, String, Number, Punctuation }

    private readonly record struct Token(int Start, int Length, TokenType Type, char Char);

    public static IReadOnlyList<SignatureSpan> Classify(string text)
    {
        var tokens = Tokenize(text);
        var kinds = new SignatureKind[tokens.Count];
        for (var i = 0; i < tokens.Count; i++)
            kinds[i] = tokens[i].Type switch
            {
                TokenType.Keyword => SignatureKind.Keyword,
                TokenType.String => SignatureKind.String,
                TokenType.Number => SignatureKind.Number,
                _ => SignatureKind.Plain
            };

        var plainUntil = LeadingLabelEnd(tokens);
        var isParameterHover = plainUntil > 0 && Text(text, tokens[1]) == "parameter";
        var parenDepth = 0;
        var angleDepth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Type == TokenType.Punctuation)
            {
                switch (token.Char)
                {
                    case '(': parenDepth++; break;
                    case ')': parenDepth = Math.Max(0, parenDepth - 1); break;
                    case '<': angleDepth++; break;
                    case '>': angleDepth = Math.Max(0, angleDepth - 1); break;
                }
                continue;
            }
            if (token.Type != TokenType.Name || i < plainUntil || IsPunctuation(tokens, i - 1, '.'))
                continue;

            // A chain of names: A.B<T>.C - each name's index; the token after the chain is `after`.
            var chain = new List<int> { i };
            var after = SkipGenerics(tokens, i + 1);
            while (IsPunctuation(tokens, after, '.') && after + 1 < tokens.Count && tokens[after + 1].Type == TokenType.Name)
            {
                chain.Add(after + 1);
                after = SkipGenerics(tokens, after + 2);
            }

            var before = i - 1 >= 0 ? tokens[i - 1] : (Token?)null;
            var next = after < tokens.Count ? tokens[after] : (Token?)null;
            var last = chain[^1];
            var lastName = Text(text, tokens[last]);

            if (before is { Type: TokenType.Keyword } keyword && Text(text, keyword) == "namespace")
            {
                foreach (var index in chain)
                    kinds[index] = SignatureKind.Namespace;
                continue;
            }

            SignatureKind lastKind;
            var isType = false;
            var isConstructor = false;
            if (next is { Char: '(' } && !(before is { Type: TokenType.Keyword } k && Text(text, k) == "new"))
            {
                // Foo.Foo( is a constructor: VS colours its name as the class.
                isType = isConstructor = chain.Count >= 2 && Text(text, tokens[chain[^2]]) == lastName;
                lastKind = isType ? TypeKind(lastName) : SignatureKind.Method;
            }
            else if (angleDepth > 0
                     || chain.Count == tokens.Count
                     || (chain.Count > 1 && before is null && next is null)   // the whole text is a type name (XAML)
                     || before is { Type: TokenType.Keyword } declaration && TypeDeclarations.Contains(Text(text, declaration))
                     || before is { Char: ':' }
                     || next is { Type: TokenType.Name } or { Char: '[' or '?' or '*' or '(' }
                     || next is { Type: TokenType.Keyword } nextKeyword && Text(text, nextKeyword) is "this" or "where")
            {
                isType = true;
                lastKind = TypeKind(lastName);
            }
            else if (chain.Count > 1)
                lastKind = SignatureKind.Property;
            else if (char.IsUpper(lastName[0]) && next is not { Char: '=' })
            {
                isType = true;
                lastKind = TypeKind(lastName);
            }
            else
                lastKind = isParameterHover || parenDepth > 0 && before is { Type: TokenType.Name or TokenType.Keyword } or { Char: '>' or ']' or '?' }
                    ? SignatureKind.Parameter
                    : SignatureKind.Variable;

            kinds[last] = lastKind;
            // What comes before the last name: its type (when it's a member), and namespaces before that. A name
            // with type arguments (List<T>.Enumerator) is a type wherever it stands.
            for (var c = chain.Count - 2; c >= 0; c--)
            {
                var index = chain[c];
                var name = Text(text, tokens[index]);
                var isMemberOwner = c == chain.Count - 2 && (!isType || isConstructor);
                var hasTypeArguments = IsPunctuation(tokens, index + 1, '<');
                kinds[index] = isMemberOwner || hasTypeArguments ? TypeKind(name) : SignatureKind.Namespace;
            }
        }

        var spans = new List<SignatureSpan>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
            if (kinds[i] != SignatureKind.Plain)
                spans.Add(new SignatureSpan(tokens[i].Start, tokens[i].Length, kinds[i]));
        return spans;
    }

    private static SignatureKind TypeKind(string name)
    {
        if (name.Length >= 2 && name[0] == 'I' && char.IsUpper(name[1]))
            return SignatureKind.Interface;
        if (name == "T" || (name.Length >= 2 && name[0] == 'T' && char.IsUpper(name[1])))
            return SignatureKind.TypeParameter;
        return SignatureKind.Class;
    }

    /// <summary>Roslyn starts some hovers with a label in brackets, "(local variable) int x": that stays plain.</summary>
    private static int LeadingLabelEnd(List<Token> tokens)
    {
        if (tokens.Count == 0 || tokens[0].Char != '(')
            return 0;
        for (var i = 1; i < tokens.Count; i++)
        {
            if (tokens[i].Char == ')')
                // Only a label when a signature follows it: "(int x, int y)" on its own is a tuple.
                return i + 1 < tokens.Count ? i + 1 : 0;
            if (tokens[i].Type is not (TokenType.Name or TokenType.Keyword))
                return 0;
        }
        return 0;
    }

    /// <summary>Past a <c>&lt;...&gt;</c> straight after a name (nested ones too); <paramref name="index"/> when there's none.</summary>
    private static int SkipGenerics(List<Token> tokens, int index)
    {
        if (!IsPunctuation(tokens, index, '<'))
            return index;
        var depth = 0;
        for (var i = index; i < tokens.Count; i++)
        {
            if (tokens[i].Char == '<')
                depth++;
            else if (tokens[i].Char == '>' && --depth == 0)
                return i + 1;
        }
        return index;
    }

    private static bool IsPunctuation(List<Token> tokens, int index, char c)
        => index >= 0 && index < tokens.Count && tokens[index].Type == TokenType.Punctuation && tokens[index].Char == c;

    private static string Text(string text, Token token) => text.Substring(token.Start, token.Length);

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            var start = i;
            if (char.IsLetter(c) || c is '_' or '@')
            {
                i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                    i++;
                var word = text[(c == '@' ? start + 1 : start)..i];
                tokens.Add(new Token(start, i - start, Keywords.Contains(word) && c != '@' ? TokenType.Keyword : TokenType.Name, '\0'));
            }
            else if (char.IsDigit(c))
            {
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '.' or '_'))
                    i++;
                tokens.Add(new Token(start, i - start, TokenType.Number, '\0'));
            }
            else if (c is '"' or '\'')
            {
                i++;
                while (i < text.Length && text[i] != c)
                    i += text[i] == '\\' ? 2 : 1;
                i = Math.Min(i + 1, text.Length);
                tokens.Add(new Token(start, i - start, TokenType.String, '\0'));
            }
            else
            {
                i++;
                tokens.Add(new Token(start, 1, TokenType.Punctuation, c));
            }
        }
        return tokens;
    }
}
