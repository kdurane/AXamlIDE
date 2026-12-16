using System.Linq;
using System.Xml.Linq;
using AXamlIDE.Services.Preview;

namespace AXamlIDE.Tests;

public sealed class PreviewResourceGalleryTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    private const string Icons = """
        <ResourceDictionary xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <!-- a comment -->
          <StreamGeometry x:Key="Icon.Close">M0 0L10 10</StreamGeometry>
          <PathGeometry x:Key="Icon &amp; Path" Figures="M0 0L5 5" />
          <DrawingImage x:Key="Logo"><GeometryDrawing Brush="Red" Geometry="M0 0L1 1" /></DrawingImage>
          <SolidColorBrush x:Key="Accent" Color="Red" />
        </ResourceDictionary>
        """;

    [Fact]
    public void Each_icon_gets_a_tile_in_document_order()
    {
        var root = XDocument.Parse(PreviewResourceGallery.Apply(Icons, "No theme")).Root!;
        var preview = root.Element(Avalonia + "Design.PreviewWith")!;

        var keys = preview.Descendants(Avalonia + "DynamicResource").Select(r => r.Attribute("ResourceKey")!.Value).ToList();
        Assert.Equal(["Icon.Close", "Icon & Path", "Logo"], keys);
        Assert.Equal(2, preview.Descendants(Avalonia + "PathIcon").Count());
        Assert.Single(preview.Descendants(Avalonia + "Image"));
        Assert.Null(preview.Descendants(Avalonia + "ThemeVariantScope").FirstOrDefault());
    }

    [Fact]
    public void Lines_stay_where_they_were()
    {
        var sent = PreviewResourceGallery.Apply(Icons, "Dark");
        Assert.Equal(Icons.Split('\n').Length, sent.Split('\n').Length);
        Assert.Equal(Icons.Split('\n')[2], sent.Split('\n')[2]);
    }

    [Fact]
    public void A_theme_wraps_the_gallery()
    {
        var root = XDocument.Parse(PreviewResourceGallery.Apply(Icons, "Dark")).Root!;
        Assert.Equal("Dark", root.Descendants(Avalonia + "ThemeVariantScope").Single().Attribute("RequestedThemeVariant")!.Value);
    }

    [Fact]
    public void A_prefixed_avalonia_namespace_is_used_for_the_gallery()
    {
        const string prefixed = """<av:ResourceDictionary xmlns:av="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><av:StreamGeometry x:Key="A">M0 0</av:StreamGeometry></av:ResourceDictionary>""";
        var root = XDocument.Parse(PreviewResourceGallery.Apply(prefixed, "No theme")).Root!;
        Assert.NotNull(root.Element(Avalonia + "Design.PreviewWith"));
    }

    [Fact]
    public void Files_it_cannot_help_are_left_alone()
    {
        const string ownPreview = """
            <ResourceDictionary xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Design.PreviewWith><Border /></Design.PreviewWith>
              <StreamGeometry x:Key="A">M0 0</StreamGeometry>
            </ResourceDictionary>
            """;
        const string noIcons = """<ResourceDictionary xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><SolidColorBrush x:Key="A" Color="Red" /></ResourceDictionary>""";
        const string control = """<UserControl xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><UserControl.Resources><StreamGeometry x:Key="A">M0 0</StreamGeometry></UserControl.Resources></UserControl>""";
        const string halfTyped = """<ResourceDictionary xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><StreamGeometry x:Key="A">M0 0</Stream""";

        Assert.Equal(ownPreview, PreviewResourceGallery.Apply(ownPreview, "Dark"));
        Assert.Equal(noIcons, PreviewResourceGallery.Apply(noIcons, "Dark"));
        Assert.Equal(control, PreviewResourceGallery.Apply(control, "Dark"));
        Assert.Equal(halfTyped, PreviewResourceGallery.Apply(halfTyped, "Dark"));
    }
}
