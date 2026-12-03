using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Services.Workspace;

/// <summary>
/// A type and the file named after it, renamed together (Visual Studio and Rider): renaming class Foo in Foo.cs
/// offers to rename the file, and renaming Foo.cs in the explorer offers to rename class Foo. A view's class lives in
/// Foo.axaml.cs, so the pair is Foo.axaml (with its code-behind) and its x:Class.
/// </summary>
public static class TypeFileRename
{
    /// <summary>The type name a file is named after: Foo.cs, Foo.axaml.cs and Foo.axaml give Foo; null for other files.</summary>
    public static string? TypeNameOf(string path)
    {
        var name = Path.GetFileName(path);
        foreach (var extension in (string[])[".axaml.cs", ".cs", ".axaml"])
            if (name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return name[..^extension.Length];
        return null;
    }

    /// <summary>
    /// The file to rename for a type declared in <paramref name="codePath"/>: the .axaml for a code-behind (its
    /// .axaml.cs goes with it), else the .cs file itself.
    /// </summary>
    public static string FileToRename(string codePath)
        => codePath.EndsWith(".axaml.cs", StringComparison.OrdinalIgnoreCase) && File.Exists(codePath[..^3]) ? codePath[..^3] : codePath;

    /// <summary>The C# file that declares the type a file is named after: itself for a .cs, the code-behind for an .axaml (null without one).</summary>
    public static string? CodeFileOf(string path)
        => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? path
            : path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase) && File.Exists(path + ".cs") ? path + ".cs"
            : null;

    /// <summary><paramref name="path"/>'s name with the type part changed: Foo.axaml.cs and Bar give Bar.axaml.cs.</summary>
    public static string RenamedFileName(string path, string newTypeName)
    {
        var name = Path.GetFileName(path);
        return TypeNameOf(path) is { } typeName ? newTypeName + name[typeName.Length..] : name;
    }

    /// <summary>Whether <paramref name="name"/> can be a C# type name as typed (letters, digits and _, not starting with a digit).</summary>
    public static bool IsIdentifier(string name)
        => name.Length > 0 && !char.IsDigit(name[0]) && name.All(c => char.IsLetterOrDigit(c) || c == '_');

    /// <summary>
    /// The type named <paramref name="typeName"/> among a file's document symbols (Roslyn's Sample.Foo&lt;T&gt; counts), or
    /// null. Nested types count too, as long as the name matches.
    /// </summary>
    public static LspDocumentSymbol? FindType(IEnumerable<LspDocumentSymbol> symbols, string typeName)
        => symbols.FirstOrDefault(symbol => IsType(symbol.Kind) && BareName(symbol.Name) == typeName);

    private static bool IsType(int kind)
        => kind is LspSymbolKind.Class or LspSymbolKind.Struct or LspSymbolKind.Interface or LspSymbolKind.Enum;

    /// <summary>Roslyn names a type with its namespace and type parameters (Sample.Foo&lt;T&gt;): just Foo.</summary>
    private static string BareName(string name)
    {
        if (name.IndexOf('<') is var generic and > 0)
            name = name[..generic];
        return name[(name.LastIndexOf('.') + 1)..];
    }

    /// <summary>
    /// The edit that renames the class in an .axaml's x:Class (Ns.Foo to Ns.Bar), or null when its x:Class isn't
    /// <paramref name="oldName"/>. Roslyn's rename doesn't see .axaml, and without this the view's generated
    /// partial class keeps the old name.
    /// </summary>
    public static (int Start, int Length, string Text)? XClassEdit(string axamlText, string oldName, string newName)
    {
        if (XamlText.Class(axamlText) is not { } xClass)
            return null;
        var dot = xClass.Name.LastIndexOf('.');
        var name = xClass.Name[(dot + 1)..];
        return name == oldName ? (xClass.Start + dot + 1, name.Length, newName) : null;
    }

    /// <summary><see cref="XClassEdit"/> as an LSP edit (lines and characters from 0), to apply with the rename's own.</summary>
    public static (LspRange Range, string NewText)? XClassLspEdit(string axamlText, string oldName, string newName)
    {
        if (XClassEdit(axamlText, oldName, newName) is not var (start, length, newText))
            return null;
        return (RangeOf(axamlText, start, length), newText);
    }

    /// <summary>
    /// The edits that rename type <paramref name="oldName"/> of namespace <paramref name="ns"/> where an .axaml uses
    /// it through a prefix: elements and attached properties (&lt;local:Foo&gt;, local:Foo.Bar), x:DataType="local:Foo",
    /// {x:Type local:Foo}, and style selectors (local|Foo). Roslyn's rename doesn't see .axaml, and the XAML compiler
    /// fails on a name that no longer exists.
    /// </summary>
    public static List<(LspRange Range, string NewText)> XamlUseEdits(string axamlText, string ns, string oldName, string newName)
    {
        var edits = new List<(LspRange, string)>();
        foreach (var xmlns in XamlText.Namespaces(axamlText).Where(x => x.Namespace == ns).DistinctBy(x => x.Prefix))
            foreach (var separator in (char[])[':', '|'])
                foreach (var at in Words.FindPrefixed(axamlText, xmlns.Prefix, oldName, separator))
                    edits.Add((RangeOf(axamlText, at + xmlns.Prefix.Length + 1, oldName.Length), newName));
        return edits;
    }

    /// <summary>
    /// The namespace of <paramref name="type"/>, one of a C# file's document symbols, when XAML can name it with a
    /// prefix: null for a type nested in another, or with no namespace.
    /// </summary>
    public static string? XamlNamespaceOf(string codeText, IEnumerable<LspDocumentSymbol> symbols, LspDocumentSymbol type)
    {
        var nested = symbols.Any(other => other != type && IsType(other.Kind) && Contains(other.Range, type.Range));
        return nested ? null : CSharpText.Namespace(codeText)?.Name;

        static bool Contains(LspRange outer, LspRange inner)
            => (outer.StartLine, outer.StartChar).CompareTo((inner.StartLine, inner.StartChar)) <= 0
               && (outer.EndLine, outer.EndChar).CompareTo((inner.EndLine, inner.EndChar)) >= 0;
    }

    /// <summary>The type whose name is at <paramref name="at"/> (where Go to Definition lands), or null.</summary>
    public static LspDocumentSymbol? TypeAt(IEnumerable<LspDocumentSymbol> symbols, LspRange at)
        => symbols.FirstOrDefault(symbol => IsType(symbol.Kind)
                                            && symbol.SelectionRange.StartLine == at.StartLine
                                            && symbol.SelectionRange.StartChar == at.StartChar);

    /// <summary>An LSP range (lines and characters from 0) for a span of text.</summary>
    private static LspRange RangeOf(string text, int start, int length)
    {
        var (startLine, startChar) = LineAndCharacter(text, start);
        var (endLine, endChar) = LineAndCharacter(text, start + length);
        return new LspRange(startLine, startChar, endLine, endChar);

        static (int Line, int Character) LineAndCharacter(string text, int offset)
        {
            var lineStart = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
            return (text.AsSpan(0, lineStart).Count('\n'), offset - lineStart);
        }
    }

    /// <summary>"class", "struct", "interface" or "enum", for a type symbol's LSP kind.</summary>
    public static string KindName(int kind) => kind switch
    {
        LspSymbolKind.Struct => "struct",
        LspSymbolKind.Interface => "interface",
        LspSymbolKind.Enum => "enum",
        _ => "class"
    };
}
