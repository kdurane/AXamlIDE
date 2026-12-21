using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using AXamlIDE.Models;
using AXamlIDE.Services.Settings;

namespace AXamlIDE.Views;

/// <summary>
/// Settings > Appearance > Interface text size. Every UI font size is a {DynamicResource UiFontSizeN}, N being its
/// size at the designed 12 (UiFontSize12 for body text, UiFontSize18 for headings, UiFontSize11 for small labels);
/// this sets each to N x (chosen size / 12) in the app's resources, so all text keeps its proportions and Avalonia
/// updates it everywhere at once, menus, tooltips and floating windows included. The Fluent and Dock themes' own
/// font sizes (buttons, tooltips, dock tabs) are scaled the same way from their original values.
/// Icons and spacing stay as they are. The editor and terminal keep their own font settings.
/// </summary>
public sealed class UiFontSizes
{
    /// <summary>The sizes our XAML uses, as written at 12; each has a UiFontSizeN resource.</summary>
    public static readonly double[] DesignSizes = [10, 11, 12, 12.5, 13, 14, 15, 16, 17, 18, 20, 22, 28];

    /// <summary>The themes' font size resources, scaled from what the theme set.</summary>
    private static readonly string[] ThemeKeys =
    [
        "ControlContentThemeFontSize", "ToolTipContentThemeFontSize", "TabItemHeaderFontSize", "GroupBoxHeaderFontSize",
        "DockFontSizeNormal", "DockDialogTitleFontSize", "DockDragPreviewFontSize", "DockOverlayMessageFontSize",
        "DockSelectorOverlayBadgeFontSize"
    ];

    private readonly IEditorSettings _settings;
    private Dictionary<string, double>? _themeSizes;   // the themes' own values, read before the first change

    public UiFontSizes(IEditorSettings settings)
    {
        _settings = settings;
        settings.PropertyChanged += OnSettingsChanged;
    }

    /// <summary>The resource name for a size as written at 12: UiFontSize11, UiFontSize12.5.</summary>
    public static string KeyFor(double designSize) => "UiFontSize" + designSize.ToString(CultureInfo.InvariantCulture);

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IEditorSettings.UiFontSize))
            Apply();
    }

    /// <summary>Set every size for the chosen text size (call once at startup, before the first window).</summary>
    public void Apply()
    {
        if (Application.Current is not { } app)
            return;

        if (_themeSizes is null)
        {
            _themeSizes = [];
            foreach (var key in ThemeKeys)
                if (app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is double size)
                    _themeSizes[key] = size;
        }

        var scale = _settings.UiFontSize / EditorSettings.DefaultUiFontSize;
        foreach (var size in DesignSizes)
            app.Resources[KeyFor(size)] = Round(size * scale);
        foreach (var (key, size) in _themeSizes)
            app.Resources[key] = Round(size * scale);
    }

    /// <summary>To the half pixel: text lands on whole or half pixels instead of 13.333.</summary>
    private static double Round(double size) => System.Math.Round(size * 2) / 2;
}
