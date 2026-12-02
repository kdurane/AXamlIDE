using System.Linq;
using AXamlIDE.Services.CSharp;

namespace AXamlIDE.Tests;

public sealed class SignatureClassifierTests
{
    /// <summary>Each coloured piece as "text:Kind", in order (plain text left out).</summary>
    private static string Describe(string signature)
        => string.Join(" ", SignatureClassifier.Classify(signature)
            .Select(span => $"{signature.Substring(span.Start, span.Length)}:{span.Kind}"));

    [Fact]
    public void Method_with_its_type_namespace_and_parameters()
        => Assert.Equal("void:Keyword AXamlIDE:Namespace Editor:Namespace HoverCard:Class Create:Method HoverContent:Class content:Parameter double:Keyword size:Parameter",
            Describe("void AXamlIDE.Editor.HoverCard.Create(HoverContent content, double size)"));

    [Fact]
    public void Generic_types_type_parameters_and_interfaces()
        => Assert.Equal("IEnumerable:Interface T:TypeParameter IEnumerable:Interface T:TypeParameter Where:Method T:TypeParameter Func:Class T:TypeParameter bool:Keyword predicate:Parameter",
            Describe("IEnumerable<T> IEnumerable<T>.Where<T>(Func<T, bool> predicate)"));

    [Fact]
    public void Property_with_accessors()
        => Assert.Equal("string:Keyword Foo:Class Name:Property get:Keyword set:Keyword",
            Describe("string Foo.Name { get; set; }"));

    [Fact]
    public void Leading_label_stays_plain()
    {
        Assert.Equal("int:Keyword count:Variable", Describe("(local variable) int count"));
        Assert.Equal("string:Keyword name:Parameter", Describe("(parameter) string name"));
    }

    [Fact]
    public void Type_declaration_and_constructor()
    {
        Assert.Equal("class:Keyword AXamlIDE:Namespace Views:Namespace MainWindow:Class", Describe("class AXamlIDE.Views.MainWindow"));
        Assert.Equal("Foo:Class Foo:Class int:Keyword x:Parameter", Describe("Foo.Foo(int x)"));
    }

    [Fact]
    public void Xaml_property_and_type()
    {
        Assert.Equal("Avalonia:Namespace Controls:Namespace Button:Class Content:Property System:Namespace Object:Class",
            Describe("Avalonia.Controls.Button.Content : System.Object"));
        Assert.Equal("Avalonia:Namespace Controls:Namespace Button:Class", Describe("Avalonia.Controls.Button"));
    }

    [Fact]
    public void Default_values()
        => Assert.Equal("string:Keyword text:Parameter \"a\":String int:Keyword count:Parameter 5:Number",
            Describe("M(string text = \"a\", int count = 5)").Replace("M:Method ", ""));
}
