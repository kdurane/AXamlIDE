using System;
using System.Collections.Generic;
using System.Linq;
using AXamlIDE.Services.Workspace;
using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Services.Xaml;

/// <summary>
/// A C# property as AXAML bindings name it: the property's name and the class that declares it. Find All
/// References started in C# uses this to find the bindings to it (each binding knows its property's declaring type,
/// XamlCompletionService.BindingTarget.DeclaringFullName). Works from the C# server's document symbols for the file
/// where the property is declared.
/// </summary>
public sealed record CSharpBindingSource(string Property, IReadOnlyList<string> DeclaringTypeNames)
{
    /// <summary>
    /// The bindable property declared at <paramref name="declaration"/> (where Go to Definition lands) in a C# file:
    /// a property; an [ObservableProperty] field, which generates the property bindings use (_name, name and m_name
    /// give Name, as CommunityToolkit.Mvvm does); or a [RelayCommand] method (Save and SaveAsync give SaveCommand).
    /// Null for anything else (another method, a local, a type).
    /// </summary>
    public static CSharpBindingSource? At(string codeText, IReadOnlyList<LspDocumentSymbol> symbols, LspRange declaration)
    {
        var member = symbols.FirstOrDefault(symbol => symbol.Kind is LspSymbolKind.Property or LspSymbolKind.Field or LspSymbolKind.Method
                                                      && symbol.SelectionRange.StartLine == declaration.StartLine
                                                      && symbol.SelectionRange.StartChar == declaration.StartChar);
        if (member is null)
            return null;

        // Roslyn names members with their type and parameters: "Title : string", "Save() : void".
        var name = member.Name;
        foreach (var stop in new[] { " : ", "(" })
            if (name.IndexOf(stop, StringComparison.Ordinal) is var at and > 0)
                name = name[..at];
        var property = member.Kind switch
        {
            LspSymbolKind.Property => name,
            LspSymbolKind.Field when HasAttribute(codeText, member, "ObservableProperty") => GeneratedPropertyName(name),
            LspSymbolKind.Method when HasAttribute(codeText, member, "RelayCommand") => GeneratedCommandName(name),
            _ => null
        };
        if (string.IsNullOrEmpty(property))
            return null;

        // The types around the member, innermost first.
        var types = symbols.Where(symbol => IsType(symbol.Kind) && Contains(symbol.Range, member.Range))
            .OrderByDescending(symbol => (symbol.Range.StartLine, symbol.Range.StartChar))
            .ToList();
        if (types.Count == 0)
            return null;

        // The namespace around it (Roslyn lists namespaces as symbols too), else the file's.
        var ns = symbols.Where(symbol => symbol.Kind == LspSymbolKind.Namespace && Contains(symbol.Range, member.Range))
                     .OrderByDescending(symbol => (symbol.Range.StartLine, symbol.Range.StartChar))
                     .Select(symbol => symbol.Name)
                     .FirstOrDefault()
                 ?? CSharpText.Namespace(codeText)?.Name;
        var nested = string.Join(".", Enumerable.Reverse(types).Select(type => BareName(type.Name)));
        var innermost = TypeName(types[0].Name);
        // Roslyn may give a type's name with its namespace already (Sample.Foo<T>): take it as it is too.
        List<string> names = [nested, innermost];
        if (ns is not null)
            names.AddRange([$"{ns}.{nested}", $"{ns}.{BareName(types[0].Name)}"]);
        return new CSharpBindingSource(property, [.. names.Where(name => name.Length > 0).Distinct()]);
    }

    /// <summary>Whether a binding's property (its declaring type's full name, from the compiled metadata) is this one.</summary>
    public bool IsDeclaredBy(string declaringFullName)
        => DeclaringTypeNames.Contains(NormalizeMetadataName(declaringFullName), StringComparer.Ordinal);

    /// <summary>"Sample.Outer+Inner`1" or "Sample.Outer/Inner" as C# writes it without type arguments: "Sample.Outer.Inner".</summary>
    public static string NormalizeMetadataName(string fullName)
    {
        var chars = new System.Text.StringBuilder(fullName.Length);
        for (var i = 0; i < fullName.Length; i++)
        {
            var c = fullName[i];
            if (c == '`')
            {
                while (i + 1 < fullName.Length && char.IsAsciiDigit(fullName[i + 1]))
                    i++;
                continue;
            }
            chars.Append(c is '+' or '/' ? '.' : c);
        }
        return chars.ToString();
    }

    /// <summary>CommunityToolkit.Mvvm's property for a field: "_userName", "m_userName" and "userName" give "UserName".</summary>
    public static string GeneratedPropertyName(string fieldName)
    {
        var name = fieldName.StartsWith("m_", StringComparison.Ordinal) ? fieldName[2..] : fieldName.TrimStart('_');
        return name.Length == 0 ? "" : char.ToUpperInvariant(name[0]) + name[1..];
    }

    /// <summary>CommunityToolkit.Mvvm's command for a [RelayCommand] method: "Save" and "SaveAsync" give "SaveCommand".</summary>
    public static string GeneratedCommandName(string methodName)
        => (methodName.EndsWith("Async", StringComparison.Ordinal) && methodName.Length > 5 ? methodName[..^5] : methodName) + "Command";

    /// <summary>
    /// [<paramref name="attribute"/>] among what comes before the member's name: the text back to the previous
    /// member's end (its attributes, modifiers and type).
    /// </summary>
    private static bool HasAttribute(string codeText, LspDocumentSymbol member, string attribute)
    {
        var start = OffsetOf(codeText, member.SelectionRange.StartLine, member.SelectionRange.StartChar);
        var from = start;
        while (from > 0 && codeText[from - 1] is not (';' or '{' or '}'))
            from--;
        var before = codeText.AsSpan(from, start - from);
        return before.Contains("[" + attribute, StringComparison.Ordinal) || before.Contains(", " + attribute, StringComparison.Ordinal)
               || before.Contains("." + attribute, StringComparison.Ordinal);
    }

    private static int OffsetOf(string text, int line, int character)
    {
        var offset = 0;
        for (var i = 0; i < line && offset >= 0; i++)
        {
            offset = text.IndexOf('\n', offset);
            if (offset >= 0)
                offset++;
        }
        return offset < 0 ? text.Length : Math.Min(offset + character, text.Length);
    }

    private static bool IsType(int kind)
        => kind is LspSymbolKind.Class or LspSymbolKind.Struct or LspSymbolKind.Interface;

    private static bool Contains(LspRange outer, LspRange inner)
        => (outer.StartLine, outer.StartChar).CompareTo((inner.StartLine, inner.StartChar)) <= 0
           && (outer.EndLine, outer.EndChar).CompareTo((inner.EndLine, inner.EndChar)) >= 0;

    /// <summary>A type's name without type arguments, keeping any namespace Roslyn put on it: "Sample.Foo&lt;T&gt;" gives "Sample.Foo".</summary>
    private static string TypeName(string name) => name.IndexOf('<') is var generic and > 0 ? name[..generic] : name;

    /// <summary>Just the type's own name: "Sample.Foo&lt;T&gt;" gives "Foo".</summary>
    private static string BareName(string name)
    {
        var withoutArguments = TypeName(name);
        return withoutArguments[(withoutArguments.LastIndexOf('.') + 1)..];
    }
}
