using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace AXamlIDE.Services.Preview;

/// <summary>
/// Makes a XAML document preview in the Light or Dark theme (the preview's theme drop-down), without
/// changing how it loads:
///
///   Window, Application, ThemeVariantScope   RequestedThemeVariant is set on the root
///   UserControl and other content controls   the single content element is wrapped:
///                                            &lt;ThemeVariantScope RequestedThemeVariant="Dark"&gt;&lt;Border Background=...&gt;content
///   anything else (Styles, a Panel with several children...)   left as it is
///
/// The root itself is never wrapped: its xmlns declarations and x:Class must stay on the root element.
/// The changes are a few insertions into the text, with no new lines, so every element keeps its line (the preview's
/// errors and click-to-code positions still match the document; <see cref="PreviewSource"/> maps the columns).
/// </summary>
public static class PreviewThemeVariant
{
    private const string Avalonia = "https://github.com/avaloniaui";

    /// <summary>The document to preview in <paramref name="theme"/> ("Light" or "Dark"); unchanged for any other value.</summary>
    public static string Apply(string xaml, string theme) => TextEdit.Apply(xaml, Edits(xaml, theme));

    /// <summary>The changes <see cref="Apply"/> makes; none for "No theme" or a document it leaves alone.</summary>
    public static IReadOnlyList<TextEdit> Edits(string xaml, string theme)
    {
        if (theme is not ("Light" or "Dark") || Root(xaml) is not { } root || XamlElementSpans.Read(xaml) is not [var rootSpan, ..] elements)
            return [];

        if (rootSpan.Name is "Window" or "Application" or "ThemeVariantScope")
        {
            return root.ThemeValue is { } value
                ? [new TextEdit(value.Start, value.Length, theme)]
                : [new TextEdit(rootSpan.NameStart + rootSpan.Name.Length + root.NamePrefixLength, 0, $" RequestedThemeVariant=\"{theme}\"")];
        }

        // Content is what isn't a property element (UserControl.Styles, Design.DataContext...).
        var content = elements.Where(element => element.Parent == 0 && !element.IsPropertyElement).ToList();
        if (content.Count != 1 || rootSpan.Name is "Styles" or "Style" or "ResourceDictionary" || root.AvaloniaPrefix is not { } prefix)
            return [];

        var p = prefix.Length > 0 ? prefix + ":" : "";
        var child = content[0];
        return
        [
            new TextEdit(child.Start, 0,
                $"<{p}ThemeVariantScope RequestedThemeVariant=\"{theme}\"><{p}Border Background=\"{{DynamicResource SystemControlBackgroundAltHighBrush}}\">"),
            new TextEdit(child.End, 0, $"</{p}Border></{p}ThemeVariantScope>")
        ];
    }

    private sealed record RootInfo(int NamePrefixLength, string? AvaloniaPrefix, (int Start, int Length)? ThemeValue);

    /// <summary>What the root element says: its prefix, the Avalonia namespace's prefix, and an existing RequestedThemeVariant value.</summary>
    private static RootInfo? Root(string xaml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xaml),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            if (reader.MoveToContent() != XmlNodeType.Element)
                return null;
            var prefixLength = reader.Prefix.Length > 0 ? reader.Prefix.Length + 1 : 0;
            string? avaloniaPrefix = null;
            while (reader.MoveToNextAttribute())
            {
                if (reader.Value == Avalonia && reader.Name == "xmlns")
                    avaloniaPrefix = "";
                else if (reader.Value == Avalonia && reader.Prefix == "xmlns")
                    avaloniaPrefix ??= reader.LocalName;
            }
            reader.MoveToElement();
            (int, int)? value = null;
            if (reader.MoveToAttribute("RequestedThemeVariant"))
            {
                var info = (IXmlLineInfo)reader;
                var at = new LineStarts(xaml).Offset(info.LineNumber, info.LinePosition);
                var quote = xaml.IndexOfAny(['"', '\''], at);
                var close = quote < 0 ? -1 : xaml.IndexOf(xaml[quote], quote + 1);
                if (close > quote)
                    value = (quote + 1, close - quote - 1);
            }
            return new RootInfo(prefixLength, avaloniaPrefix, value);
        }
        catch (XmlException)
        {
            return null;   // the preview reports the error itself
        }
    }
}
