using AXamlIDE.Services.CSharp;

namespace AXamlIDE.Tests;

public sealed class AutoPropertyAccessorsTests
{
    /// <summary>The text with '{' typed at '|' (and the '}' brace completion adds), accepted; null when nothing's suggested.</summary>
    private static string? Accept(string before, bool autoClosed = true)
    {
        var at = before.IndexOf('|');
        var text = before.Remove(at, 1).Insert(at, autoClosed ? "{}" : "{");
        if (AutoPropertyAccessors.ExpandAfterBrace(text, at) is not { } expansion)
            return null;
        var (edit, caret) = expansion;
        text = text.Remove(edit.Offset, edit.Length).Insert(edit.Offset, edit.Replacement);
        return text.Insert(caret, "|");
    }

    private static string Class(string member) => $"namespace App;\n\npublic class Model\n{{\n    {member}\n}}\n";

    [Theory]
    [InlineData("public int? AssignedCompanyId |")]
    [InlineData("public int? AssignedCompanyId|")]
    [InlineData("[Required] public string Name |")]
    [InlineData("public required List<int> Ids |")]
    [InlineData("public Dictionary<string, List<int>>? Map |")]
    [InlineData("public (int A, string B) Pair |")]
    [InlineData("public int[] Values |")]
    [InlineData("protected internal virtual System.DateTime When |")]
    [InlineData("int IHasId.Id |")]
    [InlineData("string @class |")]
    public void Property_header_is_suggested(string member)
    {
        var after = Accept(Class(member));
        var header = member.TrimEnd('|', ' ');
        Assert.Equal(Class(header + " { get; set; }|"), after);
    }

    [Fact]
    public void Without_brace_completion_the_closing_brace_comes_too()
        => Assert.Equal(Class("public int Id { get; set; }|"), Accept(Class("public int Id |"), autoClosed: false));

    [Fact]
    public void Brace_on_its_own_line_joins_the_name()
    {
        var before = "class Model\n{\n    /// <summary>The id.</summary>\n    public int Id\n    |\n}\n";
        Assert.Equal("class Model\n{\n    /// <summary>The id.</summary>\n    public int Id { get; set; }|\n}\n", Accept(before));
    }

    [Fact]
    public void Records_structs_and_interfaces_count()
    {
        Assert.NotNull(Accept("public record Person(string Name)\n{\n    public int Age |\n}\n"));
        Assert.NotNull(Accept("struct Point\n{\n    public int X |\n}\n"));
        Assert.NotNull(Accept("interface IThing\n{\n    int Id |\n}\n"));
        Assert.NotNull(Accept("class Outer\n{\n    class Inner\n    {\n        void M() { }\n        public int Id |\n    }\n}\n"));
    }

    [Theory]
    [InlineData("public class Inner |")]
    [InlineData("public event EventHandler Changed |")]
    [InlineData("public int this[int i] |")]
    [InlineData("public void Run() |")]
    [InlineData("public static implicit operator int(Model m) |")]
    [InlineData("public enum Kind |")]
    [InlineData("public int Id // the id\n    |")]
    [InlineData("public int Id = 5 |")]
    [InlineData("namespace Other |")]
    public void Other_members_arent(string member) => Assert.Null(Accept(Class(member)));

    [Theory]
    [InlineData("class A\n{\n    void M()\n    {\n        Model model |\n    }\n}\n")]          // a block in a method
    [InlineData("class A\n{\n    void M<T>() where T : class\n    {\n        Foo bar |\n    }\n}\n")]
    [InlineData("class A\n{\n    object o = new Model |\n}\n")]                               // an initializer
    [InlineData("class A\n{\n    // public int Id |\n}\n")]                                    // a comment
    [InlineData("class A\n{\n    string s = \"public int Id |\";\n}\n")]                       // a string
    [InlineData("public int Id |")]                                                             // top level
    public void Outside_a_type_body_it_isnt(string before) => Assert.Null(Accept(before));

    [Fact]
    public void Something_after_the_brace_stops_it()
        => Assert.Null(AutoPropertyAccessors.ExpandAfterBrace(Class("public int Id { get; }"), Class("public int Id { get; }").IndexOf('{', 30)));
}
