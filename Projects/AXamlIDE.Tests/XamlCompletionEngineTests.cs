using System;
using System.Collections.Generic;
using System.Linq;
using AXamlIDE.CompletionEngine;
using AXamlIDE.CompletionEngine.AssemblyMetadata;
using AXamlIDE.CompletionEngine.Completion;
using Engine = AXamlIDE.CompletionEngine.Completion.CompletionEngine;

namespace AXamlIDE.Tests;

/// <summary>
/// Completion metadata read once from the Avalonia assemblies in the test's bin/ (a few seconds), shared by the tests.
/// </summary>
public sealed class AvaloniaMetadataFixture
{
    public Metadata Metadata { get; }

    public AvaloniaMetadataFixture()
    {
        var testAssembly = typeof(AvaloniaMetadataFixture).Assembly.Location;
        var assemblies = new DepsJsonFileAssemblyProvider(testAssembly, testAssembly).GetAssemblies().Distinct().ToArray();
        Metadata = new MetadataReader(new DnlibMetadataProvider()).GetForTargetAssembly(new Assemblies(assemblies))!;
    }

    private sealed class Assemblies(string[] paths) : IAssemblyProvider
    {
        public IEnumerable<string> GetAssemblies() => paths;
    }
}

/// <summary>The XAML completion engine against real Avalonia metadata: it offers only what's valid where the caret is.</summary>
public class XamlCompletionEngineTests(AvaloniaMetadataFixture fixture) : IClassFixture<AvaloniaMetadataFixture>
{
    private const string Root = "<UserControl xmlns=\"https://github.com/avaloniaui\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" xmlns:local=\"using:AXamlIDE.Tests\">";

    private (List<string> Items, string Replaces) Complete(string body, XamlProjectInfo? project = null)
    {
        var text = Root + body;
        var set = new Engine().GetCompletions(fixture.Metadata, text, text.Length, "AXamlIDE.Tests", project);
        return (set?.Completions.Select(c => c.DisplayText).ToList() ?? [], set is null ? "" : text[set.StartPosition..]);
    }

    [Fact]
    public void Using_xmlns_offers_clr_namespaces()
    {
        var (items, replaces) = Complete("<Grid xmlns:c=\"using:Avalonia.Controls.Pri");

        Assert.Contains("Avalonia.Controls.Primitives", items);
        Assert.Single(items, i => i == "Avalonia.Controls.Primitives");   // once, though several assemblies add to it
        Assert.Equal("using:Avalonia.Controls.Pri", replaces);
    }

    [Fact]
    public void Classes_is_offered_as_an_attribute()
        => Assert.Contains("Classes", Complete("<Button Cl").Items);

    // DataGridColumn.CellStyleClasses has this shape: a get-only Classes on a non-control
    [Fact]
    public void Classes_typed_property_is_offered_as_an_attribute()
        => Assert.Contains("CellStyleClasses", Complete("<local:ClassesPropertyTestColumn Cell").Items);

    [Fact]
    public void Classes_typed_property_value_offers_style_classes()
    {
        var (items, replaces) = Complete("<UserControl.Styles><Style Selector=\"TextBlock.right\"/></UserControl.Styles>"
            + "<local:ClassesPropertyTestColumn CellStyleClasses=\"bold ri");

        Assert.Contains("right", items);
        Assert.Equal("ri", replaces);
    }

    [Fact]
    public void Attributes_already_set_are_not_offered_again()
    {
        var items = Complete("<Button Width=\"10\" Wi").Items;

        Assert.DoesNotContain("Width", items);
    }

    [Fact]
    public void Enum_like_class_values_are_offered()
    {
        var items = Complete("<TextBlock TextTrimming=\"").Items;

        Assert.Contains("CharacterEllipsis", items);
        Assert.Contains("None", items);
    }

    // DataGridColumn.Width's shape: a struct XAML reads through a [TypeConverter], with no Parse method
    [Fact]
    public void Type_converter_class_values_are_offered()
    {
        var items = Complete("<local:TypeConverterTestColumn Width=\"").Items;

        Assert.Contains("Auto", items);
        Assert.Contains("SizeToCells", items);
    }

    [Fact]
    public void Attribute_after_a_single_quoted_value()
        => Assert.Contains("Width", Complete("<Button Content='Hi' Wi").Items);

    [Fact]
    public void Panel_children_are_controls()
    {
        var items = Complete("<Grid><").Items;

        Assert.Contains("Button", items);
        Assert.DoesNotContain("SolidColorBrush", items);
        Assert.DoesNotContain("RowDefinition", items);
    }

    [Fact]
    public void Collection_property_children_are_its_items()
        => Assert.Equal(["RowDefinition"], Complete("<Grid><Grid.RowDefinitions><").Items.Where(i => !i.StartsWith('/') && i != "!--"));

    // Get-only List<KeyBinding>: a generic collection like DataGrid.Columns (ObservableCollection<DataGridColumn>)
    [Fact]
    public void Generic_collection_property_is_offered_as_a_property_element()
        => Assert.Contains("KeyBindings", Complete("<Button><Button.").Items);

    [Fact]
    public void Generic_collection_property_children_are_its_items()
        => Assert.Equal(["KeyBinding"], Complete("<Button><Button.KeyBindings><").Items.Where(i => !i.StartsWith('/') && i != "!--"));

    [Fact]
    public void Property_element_children_fit_the_property_type()
    {
        var items = Complete("<Button><Button.Background><").Items;

        Assert.Contains("SolidColorBrush", items);
        Assert.DoesNotContain("Button", items);
    }

    [Fact]
    public void Resources_take_anything()
        => Assert.Contains("SolidColorBrush", Complete("<UserControl.Resources><").Items);

    [Fact]
    public void Setter_property_offers_only_avalonia_properties_of_the_selector_type()
    {
        var items = Complete("<UserControl.Styles><Style Selector=\"Button.primary:pointerover\"><Setter Property=\"C").Items;

        Assert.Contains("CornerRadius", items);
        Assert.DoesNotContain("Classes", items); // a CLR property: a Setter can't set it
    }

    [Fact]
    public void Nested_style_setters_use_the_parent_style_type()
        => Assert.Contains("FontSize", Complete("<UserControl.Styles><Style Selector=\"TextBlock\"><Style Selector=\"^:pointerover\"><Setter Property=\"Fo").Items);

    [Fact]
    public void Selector_attached_property_replaces_only_the_typed_name()
    {
        var (items, replaces) = Complete("<UserControl.Styles><Style Selector=\"Button[(Grid.Ro");

        Assert.Contains("Row", items);
        Assert.Equal("Ro", replaces);
    }

    [Fact]
    public void Selector_property_replaces_only_the_typed_name()
    {
        var (items, replaces) = Complete("<UserControl.Styles><Style Selector=\"Button[IsDef");

        Assert.Equal(["IsDefault"], items);
        Assert.Equal("IsDef", replaces);
    }

    [Fact]
    public void Resource_keys_come_from_the_document_and_project()
    {
        var items = Complete(
            "<UserControl.Resources><SolidColorBrush x:Key=\"LocalBrush\"/></UserControl.Resources><Button Background=\"{StaticResource ",
            new XamlProjectInfo(["AppBrush"], [])).Items;

        Assert.Contains("LocalBrush", items);
        Assert.Contains("AppBrush", items);
        Assert.DoesNotContain("ThemeAccentBrush", items); // the old 0.10 theme's keys
    }

    [Fact]
    public void Classes_value_offers_the_project_style_classes()
    {
        var (items, replaces) = Complete("<Button Classes=\"primary to", new XamlProjectInfo([], ["toolbar", "primary"]));

        Assert.Equal(["toolbar"], items);
        Assert.Equal("to", replaces);
    }

    [Fact]
    public void Template_binding_offers_the_target_type_properties()
    {
        var items = Complete("<UserControl.Styles><ControlTheme TargetType=\"Button\"><Setter Property=\"Template\"><ControlTemplate>"
                             + "<Border Background=\"{TemplateBinding ").Items;

        Assert.Contains("Background", items);
        Assert.Contains("CornerRadius", items);
        Assert.DoesNotContain("Orientation", items); // StackPanel's, not Button's
    }

    [Fact]
    public void Binding_to_a_named_element_uses_its_type()
        => Assert.Contains("Text", Complete("<TextBox Name=\"Search\"/><TextBlock Text=\"{Binding #Search.Te").Items);

    [Fact]
    public void Binding_path_follows_an_indexer_to_the_item_type()
        => Assert.Contains("Width", Complete("<StackPanel Name=\"Panel\"/><TextBlock Text=\"{Binding #Panel.Children[0].Wi").Items);

    [Fact]
    public void Binding_path_follows_a_cast()
        => Assert.Contains("Watermark", Complete("<TextBlock Text=\"{Binding $self.((TextBox)Tag).Water").Items);

    [Fact]
    public void Binding_path_follows_a_generic_collection_to_its_item_type()
        => Assert.Contains("Title", Complete("<UserControl.DataContext><local:BindingPathTestViewModel/></UserControl.DataContext>"
            + "<TextBlock x:DataType=\"local:BindingPathTestViewModel\" Text=\"{Binding Rows[0].Ti").Items);

    [Fact]
    public void Binding_path_offers_the_item_properties_straight_after_the_dot()
        => Assert.Contains("Title", Complete("<TextBlock x:DataType=\"local:BindingPathTestViewModel\" Text=\"{Binding Rows[0].").Items);

    [Theory]
    [InlineData("Rows[0].", "")]
    [InlineData("NullableRows.Cou", "Cou")]
    [InlineData("Rows[0].Ti", "Ti")]
    [InlineData("((local:BindingPathTestRow)Tag).Ti", "Ti")]
    public void Binding_path_completion_replaces_only_the_last_name(string path, string replaces)
        => Assert.Equal(replaces, Complete("<TextBlock x:DataType=\"local:BindingPathTestViewModel\" Text=\"{Binding " + path).Replaces);

    [Fact]
    public void Binding_path_follows_a_nullable_generic_collection()
        => Assert.Contains("Title", Complete("<TextBlock x:DataType=\"local:BindingPathTestViewModel\" Text=\"{Binding NullableRows[0].").Items);

    [Fact]
    public void Binding_target_resolves_through_an_indexer()
    {
        var text = Root + "<StackPanel Name=\"Panel\"/><TextBlock Text=\"{Binding #Panel.Children[0].Width}\"/>";
        var engine = new Engine();
        var offset = text.IndexOf("Width", System.StringComparison.Ordinal) + 2;
        engine.GetCompletions(fixture.Metadata, text, offset, "AXamlIDE.Tests");
        var parser = AXamlIDE.CompletionEngine.Parsing.XmlParser.Parse(text.AsMemory(0, offset));

        var resolved = engine.ResolveBindingPathSegment(parser, "#Panel.Children[0].Width", 2);

        Assert.NotNull(resolved);
        Assert.Equal("Width", resolved.Value.Property.Name);
    }

    [Fact]
    public void Binding_target_knows_the_class_that_declares_the_property()
    {
        // Find All References from C# matches bindings by the declaring class, so a base class's property counts.
        var text = Root + "<TextBlock x:DataType=\"local:BindingPathTestViewModel\" Text=\"{Binding IsBusy}\"/>";
        var engine = new Engine();
        var offset = text.IndexOf("IsBusy", System.StringComparison.Ordinal) + 2;
        engine.GetCompletions(fixture.Metadata, text, offset, "AXamlIDE.Tests");
        var parser = AXamlIDE.CompletionEngine.Parsing.XmlParser.Parse(text.AsMemory(0, offset));

        var resolved = engine.ResolveBindingPathSegment(parser, "IsBusy", 0);

        Assert.NotNull(resolved);
        Assert.Equal("AXamlIDE.Tests.BindingPathTestViewModel", resolved.Value.Owner.FullName);
        Assert.Equal("AXamlIDE.Tests.BindingPathTestViewModelBase", resolved.Value.Property.DeclaringType?.FullName);
    }

    // The ancestor's x:DataType is BindingPathTestViewModel (Rows); the element's own is BindingPathTestRow (Title).
    private const string AncestorBody =
        "<StackPanel x:DataType=\"local:BindingPathTestViewModel\"><TextBlock x:DataType=\"local:BindingPathTestRow\" Text=\"{Binding DataContext.|, RelativeSource={RelativeSource AncestorType=StackPanel}}\"/></StackPanel>";

    [Fact]
    public void Relative_source_ancestor_completes_from_the_ancestors_data_type()
    {
        var text = Root + AncestorBody.Replace("|", "");
        var caret = Root.Length + AncestorBody.IndexOf('|');
        var items = new Engine().GetCompletions(fixture.Metadata, text, caret, "AXamlIDE.Tests")?.Completions.Select(c => c.DisplayText).ToList() ?? [];

        Assert.Contains("Rows", items);
        Assert.DoesNotContain("Title", items);
    }

    [Fact]
    public void Relative_source_self_completes_the_elements_own_properties()
    {
        const string body = "<TextBlock Text=\"{Binding Fo|, RelativeSource={RelativeSource Self}}\"/>";
        var text = Root + body.Replace("|", "");
        var caret = Root.Length + body.IndexOf('|');
        var items = new Engine().GetCompletions(fixture.Metadata, text, caret, "AXamlIDE.Tests")?.Completions.Select(c => c.DisplayText).ToList() ?? [];

        Assert.Contains("FontSize", items);
    }

    [Fact]
    public void Relative_source_ancestor_resolves_a_data_context_property()
    {
        var body = AncestorBody.Replace("DataContext.|", "DataContext.Rows");
        var text = Root + body;
        var offset = text.IndexOf("Rows", System.StringComparison.Ordinal) + 1;
        var engine = new Engine();
        engine.GetCompletions(fixture.Metadata, text, offset, "AXamlIDE.Tests");
        var parser = AXamlIDE.CompletionEngine.Parsing.XmlParser.Parse(text.AsMemory(0, offset));

        var resolved = engine.ResolveBindingPathSegment(parser, "$parent[StackPanel].DataContext.Rows", 2);

        Assert.NotNull(resolved);
        Assert.Equal("AXamlIDE.Tests.BindingPathTestViewModel", resolved.Value.Owner.FullName);
    }

    [Theory]
    [InlineData("<Button><PathIcon Foreground=\"{Binding Fo|, RelativeSource={RelativeSource AncestorType=Button}}\" /></Button>", "Foreground")]
    [InlineData("<Button><PathIcon Foreground=\"{Binding Foreground, RelativeSource={RelativeSource AncestorType=Butt|}}\" /></Button>", "Button")]
    [InlineData("<Button><PathIcon Foreground=\"{Binding Foreground, RelativeSource={RelativeSource Mode=|}}\" /></Button>", "FindAncestor")]
    public void Relative_source_completes_its_path_and_arguments(string body, string expected)
    {
        var text = Root + body.Replace("|", "");
        var caret = Root.Length + body.IndexOf('|');
        var items = new Engine().GetCompletions(fixture.Metadata, text, caret, "AXamlIDE.Tests")?.Completions.Select(c => c.DisplayText).ToList() ?? [];

        Assert.Contains(expected, items);
    }

    private List<AXamlIDE.CompletionEngine.Completion.Completion> CompleteAt(string bodyWithCaret)
    {
        var text = Root + bodyWithCaret.Replace("|", "");
        var caret = Root.Length + bodyWithCaret.IndexOf('|');
        return new Engine().GetCompletions(fixture.Metadata, text, caret, "AXamlIDE.Tests")?.Completions.ToList() ?? [];
    }

    [Theory]
    [InlineData("<Button><StackPanel><PathIcon Foreground=\"{Binding f|}\" /></StackPanel></Button>")]
    [InlineData("<Button><StackPanel><PathIcon Foreground=\"{Binding |}\" /></StackPanel></Button>")]
    public void A_path_offers_the_ancestors_as_parent(string body)
    {
        var items = CompleteAt(body);
        var button = Assert.Single(items, c => c.DisplayText == "$parent[Button]");
        Assert.Equal("$parent[Button].", button.InsertText);
        Assert.True(button.TriggerCompletionAfterInsert);
        Assert.Contains(items, c => c.DisplayText == "$parent[StackPanel]");
        Assert.DoesNotContain(items, c => c.DisplayText == "$parent[PathIcon]");   // itself is $self
    }

    [Fact]
    public void Parent_bracket_lists_the_ancestors_first()
    {
        var items = CompleteAt("<Button><StackPanel><PathIcon Foreground=\"{Binding $parent[Bu|}\" /></StackPanel></Button>");
        var button = Assert.Single(items, c => c.DisplayText == "Button");
        Assert.Equal("$parent[Button].", button.InsertText);
        Assert.Equal(1, button.Priority);
    }

    [Fact]
    public void Relative_source_value_is_offered_whole()
    {
        var items = CompleteAt("<Button><StackPanel><PathIcon Foreground=\"{Binding Foreground, RelativeSource=|}\" /></StackPanel></Button>").Select(c => c.InsertText).ToList();
        Assert.Contains("{RelativeSource AncestorType=Button}", items);
        Assert.Contains("{RelativeSource AncestorType=StackPanel}", items);
        Assert.Contains("{RelativeSource Self}", items);
    }

    [Fact]
    public void Class_directive_only_on_the_root()
        => Assert.DoesNotContain("x:Class", Complete("<Button x:C").Items);
}

/// <summary>A view model for binding path tests: a generic collection whose item type the path follows.</summary>
public sealed class BindingPathTestViewModel : BindingPathTestViewModelBase
{
    public List<BindingPathTestRow> Rows { get; } = [];
    public System.Collections.ObjectModel.ObservableCollection<BindingPathTestRow>? NullableRows { get; set; }
}

/// <summary>A base class: a binding to IsBusy through BindingPathTestViewModel is declared here.</summary>
public abstract class BindingPathTestViewModelBase
{
    public bool IsBusy { get; set; }
}

/// <summary>Like DataGridColumn: not a control, with a get-only Classes the XAML fills from "a b".</summary>
public sealed class ClassesPropertyTestColumn : Avalonia.AvaloniaObject
{
    public Avalonia.Controls.Classes CellStyleClasses { get; } = new();
}

/// <summary>Like DataGridColumn: Width is a struct read from a string by a type converter.</summary>
public sealed class TypeConverterTestColumn : Avalonia.AvaloniaObject
{
    public TypeConverterTestLength Width { get; set; }
}

/// <summary>Like DataGridLength: named static values, a [TypeConverter] and no Parse.</summary>
[System.ComponentModel.TypeConverter(typeof(TypeConverterTestLengthConverter))]
public readonly struct TypeConverterTestLength
{
    public static TypeConverterTestLength Auto => default;
    public static TypeConverterTestLength SizeToCells => default;
}

public sealed class TypeConverterTestLengthConverter : System.ComponentModel.TypeConverter;

public sealed class BindingPathTestRow
{
    public string Title { get; set; } = "";
}
