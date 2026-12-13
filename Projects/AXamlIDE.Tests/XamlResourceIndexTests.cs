using System.Linq;
using AXamlIDE.Services.ColorValues;
using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Tests;

public sealed class XamlResourceIndexTests
{
    private const string Dictionary = """
        <ResourceDictionary xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <ResourceDictionary.ThemeDictionaries>
                <ResourceDictionary x:Key="Dark">
                    <Color x:Key="AccentColor">#FF007ACC</Color>
                    <SolidColorBrush x:Key="PanelBrush" Color="#252526" />
                </ResourceDictionary>
                <ResourceDictionary x:Key="Light">
                    <Color x:Key="AccentColor">White</Color>
                    <SolidColorBrush x:Key="PanelBrush" Color="#F3F3F3" />
                </ResourceDictionary>
            </ResourceDictionary.ThemeDictionaries>
            <SolidColorBrush x:Key="AccentBrush" Color="{StaticResource AccentColor}" />
            <x:Double x:Key="RowHeight">22</x:Double>
            <ControlTheme x:Key="FlatButton" TargetType="Button">
                <Setter Property="Background" Value="Transparent" />
            </ControlTheme>
        </ResourceDictionary>
        """;

    [Fact]
    public void Reads_keys_kinds_values_and_themes()
    {
        var resources = XamlResourceIndex.Read("/a/Theme.axaml", Dictionary);

        Assert.Equal(["AccentColor", "PanelBrush", "AccentColor", "PanelBrush", "AccentBrush", "RowHeight", "FlatButton"],
            resources.Select(r => r.Key));
        var dark = resources[1];
        Assert.Equal(("SolidColorBrush", "#252526", "Dark"), (dark.Kind, dark.Value, dark.Theme));
        Assert.Equal(new ArgbColor(255, 0x25, 0x25, 0x26), dark.Color);
        Assert.Equal(new ArgbColor(255, 255, 255, 255), resources[2].Color);
        Assert.Equal(("x:Double", "22"), (resources[5].Kind, resources[5].Value));
        Assert.Null(resources[6].Value);
        Assert.Equal(4, resources[0].Line);
    }

    [Fact]
    public void Brush_made_from_a_colour_resource_gets_its_colour()
    {
        var resources = XamlResourceIndex.ResolveColors(XamlResourceIndex.Read("/a/Theme.axaml", Dictionary));

        Assert.Equal(new ArgbColor(255, 0, 0x7A, 0xCC), resources.Single(r => r.Key == "AccentBrush").Color);
    }

    [Fact]
    public void Uses_count_whole_words_but_not_the_definition()
    {
        var view = """<Border Background="{DynamicResource AccentBrush}" Height="{StaticResource RowHeight}" Theme="{StaticResource FlatButton}" />""";
        var code = """var brush = this.FindResource("AccentBrush");""";

        var counts = XamlResourceIndex.CountUses(["AccentBrush", "AccentColor", "RowHeight", "FlatButton", "PanelBrush"], [Dictionary, view, code]);

        Assert.Equal(2, counts["AccentBrush"]);
        Assert.Equal(1, counts["AccentColor"]);   // the brush uses it
        Assert.Equal(1, counts["RowHeight"]);
        Assert.Equal(1, counts["FlatButton"]);
        Assert.Equal(0, counts["PanelBrush"]);
    }

    [Theory]
    [InlineData("{StaticResource Accent}", "Accent")]
    [InlineData(" {DynamicResource ResourceKey=Accent} ", "Accent")]
    [InlineData("#fff", null)]
    public void Referenced_key(string value, string? key) => Assert.Equal(key, XamlResourceIndex.ReferencedKey(value));
}
