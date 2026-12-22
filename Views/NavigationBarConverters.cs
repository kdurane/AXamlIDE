using Avalonia;
using Avalonia.Data.Converters;

namespace AXamlIDE.Views;

/// <summary>Converters for the navigation bar (Views/NavigationBarView).</summary>
public static class NavigationBarConverters
{
    /// <summary>An AXAML element's depth as its indent in the element list: 12 px a level.</summary>
    public static readonly IValueConverter DepthIndent =
        new FuncValueConverter<int, Thickness>(depth => new Thickness(depth * 12, 0, 0, 0));
}
