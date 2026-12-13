using System.Linq;
using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Tests;

public sealed class XamlLintTests
{
    private const string Open = """
        <UserControl xmlns="https://github.com/avaloniaui"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                     xmlns:vm="using:App.ViewModels"
                     x:Class="App.Views.MainView"
        """;

    private static XamlLintFinding[] Find(string text, string code)
        => XamlLint.Find(text, XamlLintRules.All).Where(f => f.Code == code).ToArray();

    private static string Apply(string text, XamlQuickFix fix)
    {
        foreach (var edit in fix.Edits.OrderByDescending(e => e.Start))
            text = text[..edit.Start] + edit.NewText + text[edit.End..];
        return text;
    }

    [Fact]
    public void Binding_without_DataType_is_flagged_on_the_keyword()
    {
        var text = Open + """
            >
                <TextBlock Text="{Binding Title}" />
            </UserControl>
            """;

        var finding = Assert.Single(Find(text, XamlLint.MissingDataTypeCode));
        Assert.Equal("Binding", text[finding.Start..finding.End]);
        Assert.Empty(finding.Fixes);
    }

    [Fact]
    public void DataType_above_or_a_DataTemplate_DataType_covers_bindings()
    {
        var text = Open + """
             x:DataType="vm:MainViewModel">
                <ListBox ItemsSource="{Binding Items}">
                    <ListBox.ItemTemplate>
                        <DataTemplate DataType="vm:Item">
                            <TextBlock Text="{Binding Name}" />
                        </DataTemplate>
                    </ListBox.ItemTemplate>
                </ListBox>
            </UserControl>
            """;

        Assert.Empty(Find(text, XamlLint.MissingDataTypeCode));
    }

    [Fact]
    public void Bindings_with_their_own_source_or_reflection_on_purpose_are_fine()
    {
        var text = Open + """
            >
                <StackPanel x:Name="Panel">
                    <TextBlock Text="{Binding #Panel.Name}" />
                    <TextBlock Text="{Binding $parent[Window].Title}" />
                    <TextBlock Text="{Binding Tag, ElementName=Panel}" />
                    <TextBlock Text="{ReflectionBinding Title}" />
                    <Border x:CompileBindings="False"><TextBlock Text="{Binding Title}" /></Border>
                </StackPanel>
            </UserControl>
            """;

        Assert.Empty(Find(text, XamlLint.MissingDataTypeCode));
    }

    [Fact]
    public void Design_DataContext_gives_the_fix()
    {
        var text = Open + """
            >
                <Design.DataContext>
                    <vm:MainViewModel />
                </Design.DataContext>
                <TextBlock Text="{Binding Title}" />
            </UserControl>
            """;

        var fix = Assert.Single(Assert.Single(Find(text, XamlLint.MissingDataTypeCode)).Fixes);
        var fixedText = Apply(text, fix);
        Assert.Contains("x:Class=\"App.Views.MainView\" x:DataType=\"vm:MainViewModel\"", fixedText);
        Assert.Empty(Find(fixedText, XamlLint.MissingDataTypeCode));
    }

    [Fact]
    public void DesignInstance_gives_the_fix()
    {
        var text = """
            <UserControl xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                         d:DataContext="{d:DesignInstance Type=vm:ShellViewModel, IsDesignTimeCreatable=False}">
                <TextBlock Text="{Binding Title}" />
            </UserControl>
            """;

        var fix = Assert.Single(Assert.Single(Find(text, XamlLint.MissingDataTypeCode)).Fixes);
        Assert.Equal("Add x:DataType=\"vm:ShellViewModel\"", fix.Title);
    }

    [Fact]
    public void Bindings_in_styles_are_left_alone()
    {
        var text = Open + """
            >
                <UserControl.Styles>
                    <Style Selector="TextBlock">
                        <Setter Property="Text" Value="{Binding Title}" />
                    </Style>
                </UserControl.Styles>
            </UserControl>
            """;

        Assert.Empty(Find(text, XamlLint.MissingDataTypeCode));
    }

    [Fact]
    public void Colours_in_a_view_are_flagged_but_not_in_resources()
    {
        var text = Open + """
             x:DataType="vm:MainViewModel">
                <UserControl.Resources>
                    <SolidColorBrush x:Key="Accent" Color="#FF8800" />
                </UserControl.Resources>
                <Border Background="#2D2D30" BorderBrush="Red" HorizontalAlignment="Center">
                    <TextBlock Foreground="Transparent" Text="Red" />
                </Border>
            </UserControl>
            """;

        var found = Find(text, XamlLint.HardcodedColorCode).Select(f => text[f.Start..f.End]).ToArray();
        Assert.Equal(["#2D2D30", "Red"], found);
    }

    [Fact]
    public void Style_and_resource_files_have_no_colour_findings()
    {
        var text = """
            <Styles xmlns="https://github.com/avaloniaui">
                <Style Selector="Border.card"><Setter Property="Background" Value="#202020" /></Style>
                <Border Background="#123456" />
            </Styles>
            """;

        Assert.Empty(Find(text, XamlLint.HardcodedColorCode));
    }

    [Fact]
    public void Icon_only_button_is_flagged_and_the_tooltip_gives_the_name()
    {
        var text = Open + """
             x:DataType="vm:MainViewModel">
                <StackPanel>
                    <Button ToolTip.Tip="Save" Command="{Binding SaveCommand}"><PathIcon Data="{StaticResource SaveIcon}" /></Button>
                    <Button><TextBlock Text="Open" /></Button>
                    <Button>Close</Button>
                    <Button Content="Exit" />
                    <Button Classes="icon" />
                    <Button AutomationProperties.Name="Delete"><PathIcon /></Button>
                </StackPanel>
            </UserControl>
            """;

        var finding = Assert.Single(Find(text, XamlLint.IconButtonNameCode));
        Assert.Equal("Button", text[finding.Start..finding.End]);
        var fixedText = Apply(text, Assert.Single(finding.Fixes));
        Assert.Contains("ToolTip.Tip=\"Save\" AutomationProperties.Name=\"Save\"", fixedText);
        Assert.Empty(Find(fixedText, XamlLint.IconButtonNameCode));
    }

    [Fact]
    public void Rules_can_be_switched_off()
    {
        var text = Open + """
            >
                <Border Background="#2D2D30"><TextBlock Text="{Binding Title}" /></Border>
            </UserControl>
            """;

        Assert.Empty(XamlLint.Find(text, new XamlLintRules(false, false, false)));
        Assert.Single(XamlLint.Find(text, new XamlLintRules(false, true, false)));
    }

    [Fact]
    public void Half_typed_markup_does_not_throw()
    {
        foreach (var text in new[] { "<", "<Button", "<Button Background=\"#", "<Grid><Button></Grid>", "</Grid>", "<Button><PathIcon/>" })
            XamlLint.Find(text, XamlLintRules.All);
    }
}
