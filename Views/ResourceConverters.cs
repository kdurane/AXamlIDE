using Avalonia.Data.Converters;
using Avalonia.Media;

namespace AXamlIDE.Views;

/// <summary>Converters for the Resources panel's rows.</summary>
public static class ResourceConverters
{
    /// <summary>A swatch's 0xAARRGGBB as a brush to paint it with.</summary>
    public static readonly IValueConverter SwatchBrush = new FuncValueConverter<uint, IBrush>(
        argb => new SolidColorBrush(Color.FromUInt32(argb)));
}
