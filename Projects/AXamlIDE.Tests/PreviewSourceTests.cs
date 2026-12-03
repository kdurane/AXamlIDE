using System;
using System.Linq;
using AXamlIDE.Services.Preview;

namespace AXamlIDE.Tests;

public sealed class PreviewSourceTests
{
    private const string Page = """
        <UserControl xmlns="https://github.com/avaloniaui"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <UserControl.Styles><Style Selector="TextBlock" /></UserControl.Styles>
          <StackPanel>
            <TextBlock
                Text="a > b" />
            <Button Content="Go" />
          </StackPanel>
        </UserControl>
        """;

    [Fact]
    public void Elements_have_their_brackets_and_parents()
    {
        var elements = XamlElementSpans.Read(Page)!;
        Assert.Equal(["UserControl", "UserControl.Styles", "Style", "StackPanel", "TextBlock", "Button"], elements.Select(e => e.Name));
        var text = elements[4];
        Assert.Equal("<TextBlock\n        Text=\"a > b\" />", Page[text.Start..text.End]);
        Assert.Equal(text.End, text.StartTagEnd);
        Assert.Equal(3, text.Parent);
        var panel = elements[3];
        Assert.EndsWith("</StackPanel>", Page[panel.Start..panel.End]);
        Assert.Equal("<StackPanel>", Page[panel.Start..panel.StartTagEnd]);
    }

    [Fact]
    public void Half_typed_xaml_has_no_elements()
        => Assert.Null(XamlElementSpans.Read("<StackPanel><TextBlock"));

    [Fact]
    public void Avalonias_line_and_column_find_the_element_through_the_theme_wrapper()
    {
        var source = new PreviewSource(Page, PreviewThemeVariant.Edits(Page, "Dark"));
        Assert.Contains("ThemeVariantScope", source.Text);
        Assert.Equal(Page.Split('\n').Length, source.Text.Split('\n').Length);   // no line moved

        // StackPanel is on line 4, its name at column 4 of the document; the wrapper is inserted before it.
        var panel = source.Elements.Single(e => e.Name == "StackPanel");
        var (line, column) = source.SentPosition(panel);
        Assert.Equal(4, line);
        Assert.True(column > 4);
        Assert.Same(panel, source.ElementAt(line, column));
        Assert.Equal(5, source.SentPosition(source.Elements.Single(e => e.Name == "TextBlock")).Line);

        // A control the wrapper made isn't one of the document's.
        var wrapperLine = source.Text.Split('\n')[3];
        Assert.Null(source.ElementAt(4, wrapperLine.IndexOf("<Border", StringComparison.Ordinal) + 2));
    }

    [Fact]
    public void The_caret_finds_its_element_and_ancestors_without_property_elements()
    {
        var source = new PreviewSource(Page, []);
        var inButton = Page.IndexOf("Go", StringComparison.Ordinal);
        Assert.Equal(["Button", "StackPanel", "UserControl"], source.Enclosing(inButton).Select(e => e.Name));
        var inStyle = Page.IndexOf("Selector", StringComparison.Ordinal);
        Assert.Equal(["Style", "UserControl"], source.Enclosing(inStyle).Select(e => e.Name));
        var betweenChildren = Page.IndexOf("<Button", StringComparison.Ordinal) - 2;
        Assert.Equal(["StackPanel", "UserControl"], source.Enclosing(betweenChildren).Select(e => e.Name));
    }

    [Fact]
    public void A_window_keeps_its_lines_and_an_existing_theme_is_replaced()
    {
        const string window = "<Window xmlns=\"https://github.com/avaloniaui\"\n        RequestedThemeVariant=\"Light\">\n  <Grid />\n</Window>";
        var dark = PreviewThemeVariant.Apply(window, "Dark");
        Assert.Equal(window.Replace("\"Light\"", "\"Dark\""), dark);
    }

    [Fact]
    public void A_prefixed_avalonia_namespace_gets_a_prefixed_wrapper()
    {
        const string page = """<a:UserControl xmlns:a="https://github.com/avaloniaui"><a:Grid /></a:UserControl>""";
        Assert.Equal("""<a:UserControl xmlns:a="https://github.com/avaloniaui"><a:ThemeVariantScope RequestedThemeVariant="Light"><a:Border Background="{DynamicResource SystemControlBackgroundAltHighBrush}"><a:Grid /></a:Border></a:ThemeVariantScope></a:UserControl>""",
            PreviewThemeVariant.Apply(page, "Light"));
    }
}
