using AXamlIDE.CompletionEngine.Completion;

namespace AXamlIDE.Services.Lsp;

/// <summary>
/// Which code-symbol icon (Icon.Symbol.X in Styles/IconResources.axaml) goes with a completion's kind, as Visual
/// Studio and VS Code show one beside each item: class, method, property, field, event...
/// </summary>
public static class SymbolIcons
{
    /// <summary>For an LSP CompletionItemKind (C# from Roslyn); null for plain text and unknown kinds.</summary>
    public static string? ForCompletionKind(int kind) => Key(kind switch
    {
        2 or 3 or 4 => "Method",            // method, function, constructor
        5 => "Field",
        6 => "Variable",                    // Roslyn's locals and parameters
        7 => "Class",
        8 => "Interface",
        9 => "Namespace",                   // module
        10 => "Property",
        12 or 21 => "Constant",             // value, constant
        13 => "Enum",
        14 => "Keyword",
        15 => "Snippet",
        20 => "EnumMember",
        22 => "Struct",
        23 => "Event",
        24 => "Operator",
        25 => "Parameter",                  // type parameter
        11 or 16 or 17 or 18 or 19 => "Misc",   // unit, colour, file, reference, folder
        _ => null
    });

    /// <summary>For an LSP SymbolKind (document symbols, call and type hierarchy items); null for unknown kinds.</summary>
    public static string? ForSymbolKind(int kind) => Key(kind switch
    {
        3 or 4 => "Namespace",              // namespace, package
        5 => "Class",
        6 or 9 or 12 => "Method",           // method, constructor, function
        7 => "Property",
        8 => "Field",
        10 => "Enum",
        11 => "Interface",
        13 => "Variable",
        14 => "Constant",
        22 => "EnumMember",
        23 => "Struct",
        24 => "Event",
        25 => "Operator",
        26 => "Parameter",                  // type parameter
        _ => null
    });

    /// <summary>For the AXAML completion engine's kinds (flags: the first that applies wins).</summary>
    public static string? ForXamlKind(CompletionKind kind)
    {
        return Key(
            Has(CompletionKind.Class | CompletionKind.TargetTypeClass | CompletionKind.MarkupExtension) ? "Class"
            : Has(CompletionKind.Event | CompletionKind.AttachedEvent) ? "Event"
            : Has(CompletionKind.Property | CompletionKind.AttachedProperty | CompletionKind.StaticProperty | CompletionKind.DataProperty) ? "Property"
            : Has(CompletionKind.Enum) ? "EnumMember"   // the enum's values, as in Visual Studio
            : Has(CompletionKind.Namespace) ? "Namespace"
            : null);

        bool Has(CompletionKind flags) => (kind & flags) != 0;
    }

    private static string? Key(string? name) => name is null ? null : "Icon.Symbol." + name;
}
