using System.Linq;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Navigation;
using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Tests;

public sealed class OutlineTreeTests
{
    private static OutlineNode Node(string name, int kind, int start, int end)
        => new() { Name = name, Kind = kind, Start = start, End = end, NavigationOffset = start };

    // namespace N { class A { void M1(){} int P; class Inner { void X(){} } } enum E { } }
    private static OutlineNode[] Sample() =>
    [
        Node("M1", LspSymbolKind.Method, 20, 30),        // listed out of order on purpose
        Node("N", LspSymbolKind.Namespace, 0, 200),
        Node("A", LspSymbolKind.Class, 10, 120),
        Node("P", LspSymbolKind.Property, 35, 45),
        Node("Inner", LspSymbolKind.Class, 50, 110),
        Node("X", LspSymbolKind.Method, 60, 70),
        Node("E", LspSymbolKind.Enum, 130, 150),
    ];

    [Fact]
    public void Build_NestsByRange()
    {
        var roots = OutlineTree.Build(Sample());
        var n = Assert.Single(roots);
        Assert.Equal(["A", "E"], n.Children.Select(c => c.Name));
        Assert.Equal(["M1", "P", "Inner"], n.Children[0].Children.Select(c => c.Name));
        Assert.Equal("A.Inner", n.Children[0].Children[2].QualifiedTypeName);
        Assert.Equal(3, n.Children[0].Children[2].Children[0].Depth);
    }

    [Fact]
    public void PathAt_GoesDownToTheCaret()
        => Assert.Equal(["N", "A", "Inner", "X"], OutlineTree.PathAt(OutlineTree.Build(Sample()), 65).Select(n => n.Name));

    [Fact]
    public void NavigationBar_InAMember()
    {
        var state = OutlineTree.NavigationBar(OutlineTree.Build(Sample()), 25);
        Assert.Equal(["A", "Inner", "E"], state.Types.Select(t => t.Name));
        Assert.Equal("A", state.SelectedType?.Name);
        Assert.Equal(["M1", "P"], state.Members.Select(m => m.Name));
        Assert.Equal("M1", state.SelectedMember?.Name);
    }

    [Fact]
    public void NavigationBar_InANestedType()
    {
        var state = OutlineTree.NavigationBar(OutlineTree.Build(Sample()), 65);
        Assert.Equal("Inner", state.SelectedType?.Name);
        Assert.Equal("X", state.SelectedMember?.Name);
    }

    [Fact]
    public void NavigationBar_BetweenMembers_NoMember()
    {
        var state = OutlineTree.NavigationBar(OutlineTree.Build(Sample()), 32);
        Assert.Equal("A", state.SelectedType?.Name);
        Assert.Null(state.SelectedMember);
    }

    [Fact]
    public void ByName_SortsByListNameIgnoringCase()
    {
        var types = OutlineTree.NavigationBar(OutlineTree.Build(Sample()), 25).Types;
        Assert.Equal(["A", "A.Inner", "E"], OutlineTree.ByName(types.Reverse()).Select(t => t.ListName));
        Assert.Equal(["apple", "Banana", "cherry"],
            OutlineTree.ByName([Node("cherry", LspSymbolKind.Method, 0, 1), Node("Banana", LspSymbolKind.Method, 2, 3),
                Node("apple", LspSymbolKind.Method, 4, 5)]).Select(m => m.Name));
    }

    [Fact]
    public void NavigationBar_OutsideTypes_FirstType()
    {
        var state = OutlineTree.NavigationBar(OutlineTree.Build(Sample()), 5);
        Assert.Equal("A", state.SelectedType?.Name);
        Assert.Equal(["M1", "P"], state.Members.Select(m => m.Name));
        Assert.Null(state.SelectedMember);
    }

    [Fact]
    public void FromXaml_NamesElements()
    {
        const string xaml = "<Window x:Class=\"A\"><StackPanel><Button x:Name=\"Save\" /><TextBlock /></StackPanel></Window>";
        var roots = OutlineTree.FromXaml(XamlElementTree.Parse(xaml));
        Assert.Equal(["Window", "StackPanel", "Button Save", "TextBlock"], OutlineTree.Flatten(roots).Select(n => n.Name));
        var at = xaml.IndexOf("Save");
        Assert.Equal(["Window", "StackPanel", "Button Save"], OutlineTree.PathAt(roots, at).Select(n => n.Name));
    }
}
