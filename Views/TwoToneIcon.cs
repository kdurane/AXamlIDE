using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.LogicalTree;
using Avalonia.Media;

namespace AXamlIDE.Views;

/// <summary>
/// An icon in two colours, as Visual Studio's are: <see cref="Data"/> in the text colour (like a PathIcon) and
/// <see cref="AccentData"/> on top in <see cref="Accent"/> (a theme brush, e.g. the green "//" of Comment Selection).
/// Both geometries are drawn on the same 24 x 24 grid as the Material icons in Styles/IconResources.axaml, and
/// their combined bounds are scaled to the control's size, so they line up (two PathIcons would each be stretched
/// apart) and every icon fills its box alike, however much padding its shapes leave on the grid.
///
/// Or by name, with <see cref="IconKey"/> (the explorer's icons): "Icon.X" is the shape, and these optional
/// resources beside it colour it, so a list only has to say which icon: "Icon.X.Brush" (the shape's colour instead
/// of the text colour), "Icon.X.Accent" (a second shape) and "Icon.X.AccentBrush". Geometries live in
/// Styles/IconResources.axaml, brushes in Styles/ThemeResources.axaml (they follow the theme).
/// </summary>
public sealed class TwoToneIcon : Control
{
    private const double Grid = 24;

    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<TwoToneIcon, Geometry?>(nameof(Data));

    public static readonly StyledProperty<Geometry?> AccentDataProperty =
        AvaloniaProperty.Register<TwoToneIcon, Geometry?>(nameof(AccentData));

    public static readonly StyledProperty<IBrush?> AccentProperty =
        AvaloniaProperty.Register<TwoToneIcon, IBrush?>(nameof(Accent));

    public static readonly StyledProperty<string?> IconKeyProperty =
        AvaloniaProperty.Register<TwoToneIcon, string?>(nameof(IconKey));

    // What IconKey found (null without one): used in place of Data / AccentData / Accent, and the shape's own colour.
    private Geometry? _keyData, _keyAccentData;
    private IBrush? _keyBrush, _keyAccent;

    /// <summary>The text colour, inherited like a PathIcon's.</summary>
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<TwoToneIcon>();

    static TwoToneIcon()
    {
        AffectsRender<TwoToneIcon>(DataProperty, AccentDataProperty, AccentProperty, ForegroundProperty);
    }

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public Geometry? AccentData
    {
        get => GetValue(AccentDataProperty);
        set => SetValue(AccentDataProperty, value);
    }

    public IBrush? Accent
    {
        get => GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    /// <summary>An icon by resource name ("Icon.Folder"), with its colours (see the class summary).</summary>
    public string? IconKey
    {
        get => GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconKeyProperty)
            ResolveKey();
    }

    protected override void OnAttachedToLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);
        ResolveKey();
        ActualThemeVariantChanged += OnThemeChanged;
    }

    protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromLogicalTree(e);
        ActualThemeVariantChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => ResolveKey();

    private void ResolveKey()
    {
        T? Find<T>(string key) where T : class
            => this.TryFindResource(key, ActualThemeVariant, out var value) ? value as T : null;

        if (IconKey is { Length: > 0 } key)
        {
            _keyData = Find<Geometry>(key);
            _keyBrush = Find<IBrush>(key + ".Brush");
            _keyAccentData = Find<Geometry>(key + ".Accent");
            _keyAccent = Find<IBrush>(key + ".AccentBrush");
        }
        else
            (_keyData, _keyBrush, _keyAccentData, _keyAccent) = (null, null, null, null);
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsNaN(Width) ? 16 : Width,
        double.IsNaN(Height) ? 16 : Height);

    public override void Render(DrawingContext context)
    {
        // Every icon fills the control as a PathIcon does (one-colour or two, so a list of them is evenly sized and
        // matches the PathIcons beside it): the two shapes' combined bounds are fitted, so they still line up.
        var data = _keyData ?? Data;
        var accentData = _keyAccentData ?? AccentData;
        var union = (data?.Bounds, accentData?.Bounds) switch
        {
            ({ } a, { } b) => a.Union(b),
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => default,
        };
        var box = union is { Width: > 0, Height: > 0 } ? union : new Rect(0, 0, Grid, Grid);
        var scale = Math.Min(Bounds.Width / box.Width, Bounds.Height / box.Height);
        var offset = new Point((Bounds.Width - box.Width * scale) / 2 - box.X * scale,
                               (Bounds.Height - box.Height * scale) / 2 - box.Y * scale);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset.X, offset.Y)))
        {
            if (data is not null)
                context.DrawGeometry(_keyBrush ?? Foreground, null, data);
            if (accentData is not null)
                context.DrawGeometry(_keyAccent ?? Accent ?? Foreground, null, accentData);
        }
    }
}
