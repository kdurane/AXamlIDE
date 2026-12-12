using Avalonia.Data.Converters;
using Avalonia.Media;
using AXamlIDE.Editor.CodeCompletion;

namespace AXamlIDE.Views;

/// <summary>Converters for the Hierarchy panel's rows.</summary>
public static class HierarchyConverters
{
    /// <summary>An Icon.Symbol.X key as its coloured image (the completion list's icons).</summary>
    public static readonly IValueConverter SymbolIcon = new FuncValueConverter<string?, IImage?>(SymbolIconImages.For);

    /// <summary>"Loading...", "No callers" in italics.</summary>
    public static readonly IValueConverter PlaceholderStyle = new FuncValueConverter<bool, FontStyle>(
        placeholder => placeholder ? FontStyle.Italic : FontStyle.Normal);
}
