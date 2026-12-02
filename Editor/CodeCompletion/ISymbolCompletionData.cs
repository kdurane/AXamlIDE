using AvaloniaEdit.CodeCompletion;

namespace AXamlIDE.Editor.CodeCompletion;

/// <summary>
/// A completion item our list can draw itself (Styles/EditorStyles.axaml's CompletionList template): its name with
/// the typed letters highlighted (CompletionItemLabel), a dimmed note after it, and its kind's icon, which the kind
/// filters under the list go by (CompletionKindFilters).
/// </summary>
public interface ISymbolCompletionData : ICompletionData
{
    /// <summary>The name shown (and highlighted).</summary>
    string Label { get; }

    /// <summary>Shown dimmed after the name: the namespace of a type that isn't imported yet; null for none.</summary>
    string? LabelNote { get; }

    /// <summary>Its kind's icon, Icon.Symbol.X (Core's SymbolIcons); null for none.</summary>
    string? IconKey { get; }
}
