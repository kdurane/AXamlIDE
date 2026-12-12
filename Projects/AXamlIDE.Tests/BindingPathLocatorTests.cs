using System;
using System.Linq;
using AXamlIDE.CompletionEngine.Completion;
using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Tests;

public sealed class BindingPathLocatorTests
{
    private static BindingPathAtCaret? At(string textWithCaret)
    {
        var offset = textWithCaret.IndexOf('|');
        return BindingPathLocator.Find(textWithCaret.Remove(offset, 1), offset);
    }

    [Theory]
    [InlineData("""ItemsSource="{Binding Run.Startup|Projects}" """, "Run.StartupProjects", 1)]
    [InlineData("""ItemsSource="{Binding R|un.StartupProjects}" """, "Run.StartupProjects", 0)]
    [InlineData("""Text="{Binding |Name, Mode=TwoWay}" """, "Name", 0)]
    [InlineData("""Text="{CompiledBinding Path=Run.Sta|tus}" """, "Run.Status", 1)]
    [InlineData("""Text="{Binding Mode=OneWay, Path=Run.Sta|tus}" """, "Run.Status", 1)]
    [InlineData("""Text="{x:Binding Na|me}" """, "Name", 0)]
    public void Finds_the_path_and_the_segment_under_the_caret(string text, string path, int segment)
    {
        var found = At(text);

        Assert.NotNull(found);
        Assert.Equal(path, found.Path);
        Assert.Equal(segment, found.SegmentIndex);
    }

    [Theory]
    [InlineData("""Text="{Binding Name, Mo|de=TwoWay}" """)]         // another argument
    [InlineData("""Text="{DynamicResource App|Brush}" """)]          // not a binding
    [InlineData("""Te|xt="{Binding Name}" """)]                      // the attribute name
    [InlineData("""<Button Con|tent="x" />""")]                      // no markup extension
    public void Is_null_off_the_path(string text) => Assert.Null(At(text));

    [Fact]
    public void Reports_where_the_segment_is()
    {
        const string text = """ItemsSource="{Binding Run.StartupProjects}" """;
        var found = BindingPathLocator.Find(text, text.IndexOf("Startup", System.StringComparison.Ordinal) + 2);

        Assert.NotNull(found);
        Assert.Equal("StartupProjects", text.Substring(found.SegmentStart, found.SegmentLength));
    }
}

public sealed class BindingPathSyntaxTests
{
    [Theory]
    [InlineData("Run.Items", new[] { "Run", "Items" })]
    [InlineData("Items[0].Name", new[] { "Items", "Name" })]
    [InlineData("((vm:Item)Content).Name", new[] { "Content", "Name" })]
    [InlineData("(vm:Item)Content.Name", new[] { "Content", "Name" })]
    [InlineData("(Grid.Row)", new[] { "Row" })]
    [InlineData("!IsBusy", new[] { "IsBusy" })]
    [InlineData("$parent[ListBox;1].DataContext", new[] { "$parent[ListBox;1]", "DataContext" })]
    [InlineData("#Search.Text", new[] { "#Search", "Text" })]
    [InlineData("Task^.Result", new[] { "Task", "Result" })]
    [InlineData("Map[a.b].Count", new[] { "Map", "Count" })]
    public void Splits_into_names(string path, string[] names)
        => Assert.Equal(names, BindingPathSyntax.Split(path).Select(segment => segment.Name));

    [Fact]
    public void Reads_casts_indexers_and_attached_owners()
    {
        var segments = BindingPathSyntax.Split("((vm:Item)Content).Rows[1][2].(Grid.Row)");

        Assert.Equal("vm:Item", segments[0].CastType);
        Assert.Equal(2, segments[1].Indexers);
        Assert.Equal("Grid", segments[2].AttachedOwner);
        Assert.Equal("Row", segments[2].Name);
    }

    [Fact]
    public void Name_start_is_where_the_name_is()
    {
        const string path = "((vm:Item)Content).Name";
        var segment = BindingPathSyntax.Split(path)[0];

        Assert.Equal("Content", path.Substring(segment.NameStart, segment.Name.Length));
    }

    [Theory]
    [InlineData("System.Collections.Generic.List`1<App.Item>", "App.Item")]
    [InlineData("App.Item[]", "App.Item")]
    [InlineData("System.Collections.Generic.Dictionary`2<System.String,App.Item>", "App.Item")]
    [InlineData("System.Collections.Generic.List`1<System.Collections.Generic.List`1<App.Item>>", "System.Collections.Generic.List`1<App.Item>")]
    [InlineData("App.Item", null)]
    public void Item_type_of_a_collection(string type, string? item) => Assert.Equal(item, BindingPathSyntax.ItemTypeName(type));
}

public sealed class BindingPathLocatorSyntaxTests
{
    private static BindingPathAtCaret? At(string textWithCaret)
    {
        var offset = textWithCaret.IndexOf('|');
        return BindingPathLocator.Find(textWithCaret.Remove(offset, 1), offset);
    }

    [Theory]
    [InlineData("""Text="{Binding Items[0].Na|me}" """, 1, "Name")]
    [InlineData("""Text="{Binding ((vm:Item)Con|tent).Name}" """, 0, "Content")]
    [InlineData("""Text="{Binding ((vm:Item)Content).Na|me}" """, 1, "Name")]
    [InlineData("""Text="{Binding (Grid.R|ow)}" """, 0, "Row")]
    public void Finds_the_part_under_the_caret(string text, int segment, string name)
    {
        var found = At(text);
        var plain = text.Replace("|", "");

        Assert.NotNull(found);
        Assert.Equal(segment, found.SegmentIndex);
        Assert.Equal(name, plain.Substring(found.SegmentStart, found.SegmentLength));
    }

    [Fact]
    public void Element_name_starts_the_path_at_the_element()
    {
        var found = At("""Text="{Binding Te|xt, ElementName=Search}" """);

        Assert.NotNull(found);
        Assert.Equal("#Search", found.Source);
        Assert.Equal(("#Search.Text", 1), found.Resolvable);
    }

    [Theory]
    [InlineData("{Binding Da|taContext.Save, RelativeSource={RelativeSource AncestorType=Window}}", "$parent[Window].DataContext.Save")]
    [InlineData("{Binding Da|taContext.Save, RelativeSource={RelativeSource AncestorType={x:Type vm:Shell}}}", "$parent[vm:Shell].DataContext.Save")]
    [InlineData("{Binding Da|taContext, RelativeSource={RelativeSource FindAncestor, AncestorType=Border, AncestorLevel=2}}", "$parent[Border;1].DataContext")]
    [InlineData("{Binding Bo|unds, RelativeSource={RelativeSource Self}}", "$self.Bounds")]
    [InlineData("{Binding Bo|unds, RelativeSource={RelativeSource Mode=Self}}", "$self.Bounds")]
    [InlineData("{Binding Ba|ckground, RelativeSource={RelativeSource TemplatedParent}}", "$templatedParent.Background")]
    [InlineData("{Binding Va|lue, RelativeSource={RelativeSource PreviousData}}", "$none.Value")]
    [InlineData("{Binding RelativeSource={RelativeSource AncestorType=Window}, Path=Ti|tle}", "$parent[Window].Title")]
    public void Relative_source_starts_the_path_where_it_says(string binding, string resolvable)
    {
        var found = At($"Text=\"{binding}\" ");

        Assert.NotNull(found);
        Assert.Equal(resolvable, found.Resolvable.Path);
    }

    [Theory]
    [InlineData("Text=\"{Binding Da", null)]
    [InlineData("Text=\"{Binding Da, RelativeSource={RelativeSource AncestorType=Window}}\"", "$parent[Window]")]
    [InlineData("Text=\"{Binding , ElementName=box}\"", "#box")]
    [InlineData("Text=\"{StaticResource Da, ElementName=box}\"", null)]
    public void Source_at_the_caret_for_completion(string text, string? source)
    {
        var caret = text.IndexOf("Da", StringComparison.Ordinal) is var at and >= 0 ? at + 2 : text.IndexOf(" ,", StringComparison.Ordinal);
        Assert.Equal(source, AXamlIDE.CompletionEngine.Completion.BindingSourceSyntax.SourceAt(text, caret));
    }
}
