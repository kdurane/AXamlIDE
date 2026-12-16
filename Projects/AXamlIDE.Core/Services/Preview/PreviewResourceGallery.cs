using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text;
using System.Xml;

namespace AXamlIDE.Services.Preview;

/// <summary>
/// Makes an icon file previewable: a ResourceDictionary with no Design.PreviewWith gets one added, a grid showing each
/// geometry (StreamGeometry, PathGeometry...) as a PathIcon and each DrawingImage as an Image, with its key under it.
/// Avalonia's designer otherwise only says a dictionary can't be previewed. The resources are used by key with
/// DynamicResource, so the designer draws them from the dictionary itself (merged into the PreviewWith control).
///
/// The addition goes just after the root's start tag, on that line, so every element keeps its line (errors and
/// click-to-code still match the document). The preview's theme choice (Light/Dark) is applied to the grid too.
/// </summary>
public static class PreviewResourceGallery
{
    private const string Avalonia = "https://github.com/avaloniaui";
    private const string Xaml2006 = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly HashSet<string> Geometries =
    [
        "StreamGeometry", "Geometry", "PathGeometry", "EllipseGeometry", "RectangleGeometry", "LineGeometry",
        "PolylineGeometry", "GeometryGroup", "CombinedGeometry"
    ];

    private enum Kind { Geometry, Image }

    private sealed record Resource(string Key, Kind Kind);

    /// <summary>The document with the gallery added; unchanged when it isn't a dictionary of icons.</summary>
    public static string Apply(string xaml, string theme) => TextEdit.Apply(xaml, Edits(xaml, theme));

    /// <summary>The insertion <see cref="Apply"/> makes, or none.</summary>
    public static IReadOnlyList<TextEdit> Edits(string xaml, string theme)
    {
        if (Read(xaml) is not (var prefix, var resources) || resources.Count == 0
            || XamlElementSpans.Read(xaml) is not [var root, ..])
            return [];
        return [new TextEdit(root.StartTagEnd, 0, Gallery(prefix, resources, theme))];
    }

    private static string Gallery(string prefix, List<Resource> resources, string theme)
    {
        var p = prefix.Length > 0 ? prefix + ":" : "";
        var text = new StringBuilder();
        text.Append($"<{p}Design.PreviewWith>");
        var themed = theme is "Light" or "Dark";
        if (themed)
            text.Append($"<{p}ThemeVariantScope RequestedThemeVariant=\"{theme}\">");
        text.Append($"<{p}Border Background=\"{{DynamicResource SystemControlBackgroundAltHighBrush}}\" Padding=\"12\">");
        text.Append($"<{p}WrapPanel Width=\"{Columns(resources.Count) * 136}\">");
        foreach (var resource in resources)
        {
            // Element syntax for the reference: a key with spaces or commas would break the {DynamicResource ...} form.
            var key = SecurityElement.Escape(resource.Key);
            var (control, property) = resource.Kind == Kind.Geometry ? ("PathIcon", "Data") : ("Image", "Source");
            text.Append($"<{p}StackPanel Width=\"128\" Margin=\"4,6\" Spacing=\"6\">")
                .Append($"<{p}{control} Width=\"32\" Height=\"32\" HorizontalAlignment=\"Center\">")
                .Append($"<{p}{control}.{property}><{p}DynamicResource ResourceKey=\"{key}\" /></{p}{control}.{property}>")
                .Append($"</{p}{control}>")
                .Append($"<{p}TextBlock Text=\"{key}\" FontSize=\"11\" TextAlignment=\"Center\" TextWrapping=\"Wrap\" />")
                .Append($"</{p}StackPanel>");
        }
        text.Append($"</{p}WrapPanel></{p}Border>");
        if (themed)
            text.Append($"</{p}ThemeVariantScope>");
        text.Append($"</{p}Design.PreviewWith>");
        return text.ToString();
    }

    /// <summary>Up to 8 tiles a row: a handful of icons doesn't leave a wide empty strip.</summary>
    private static int Columns(int count) => count < 8 ? count : 8;

    /// <summary>
    /// The Avalonia namespace's prefix and the root's icon resources (in document order), or null when the root isn't
    /// a ResourceDictionary, already has a Design.PreviewWith, or the text isn't well-formed yet.
    /// </summary>
    private static (string Prefix, List<Resource> Resources)? Read(string xaml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xaml),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "ResourceDictionary" || reader.NamespaceURI != Avalonia)
                return null;
            var prefix = reader.Prefix;
            var resources = new List<Resource>();
            if (reader.IsEmptyElement)
                return null;
            var depth = reader.Depth;
            while (reader.Read() && reader.Depth > depth)
            {
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
                    continue;
                if (reader.NamespaceURI == Avalonia && reader.LocalName == "Design.PreviewWith")
                    return null;   // the file says how to preview it
                var kind = reader.NamespaceURI != Avalonia ? (Kind?)null
                    : Geometries.Contains(reader.LocalName) ? Kind.Geometry
                    : reader.LocalName == "DrawingImage" ? Kind.Image
                    : null;
                // A key like {x:Type Button} isn't one a DynamicResource can name by text.
                if (kind is { } found && reader.GetAttribute("Key", Xaml2006) is { Length: > 0 } key && key[0] != '{')
                    resources.Add(new Resource(key, found));
            }
            return (prefix, resources);
        }
        catch (XmlException)
        {
            return null;   // half typed: the preview reports the error itself
        }
    }
}
