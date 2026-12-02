using Avalonia;
using Avalonia.Media;
using AXamlIDE.Views;

namespace AXamlIDE.Editor.CodeCompletion;

/// <summary>
/// A code-symbol icon (Icon.Symbol.X, see Core's SymbolIcons) as an image, for AvaloniaEdit's completion list, which
/// shows each item's <c>ICompletionData.Image</c>: the shape in Icon.Symbol.X.Brush, or the list's text colour.
/// Made when asked (rows are realised as they scroll into view), so a theme switch shows in the next list.
/// </summary>
public static class SymbolIconImages
{
    public static IImage? For(string? key)
    {
        if (key is null || Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out var found) != true
            || found is not Geometry geometry)
            return null;
        return new DrawingImage(new GeometryDrawing
        {
            Geometry = geometry,
            Brush = ThemeBrushes.Get(key + ".Brush") ?? ThemeBrushes.Get("CompletionListForegroundBrush") ?? Brushes.Gray
        });
    }
}
