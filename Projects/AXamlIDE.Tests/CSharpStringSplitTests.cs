using AXamlIDE.Services.CSharp;

namespace AXamlIDE.Tests;

public sealed class CSharpStringSplitTests
{
    /// <summary>What string the '|' in <paramref name="code"/> is in.</summary>
    private static SplittableString At(string code) => CSharpStringSplit.KindAt(code.Replace("|", ""), code.IndexOf('|'));

    [Theory]
    [InlineData("var s = \"abc|def\";")]
    [InlineData("var s = \"|abc\";")]
    [InlineData("var s = \"abc|\";")]
    [InlineData("var s = \"a\\\"b|c\";")]
    [InlineData("var c = '\"'; var s = \"ab|c\";")]
    [InlineData("// \"\nvar s = \"ab|c\";")]
    [InlineData("/* \" */ var s = \"ab|c\";")]
    [InlineData("var r = \"\"\"\n \" \n\"\"\"; var s = \"ab|c\";")]
    [InlineData("var v = @\"a\"\"\nb\"; var s = \"ab|c\";")]
    [InlineData("#region \"x\nvar s = \"ab|c\";")]
    [InlineData("var b = \"ab|c\"u8;")]
    public void Regular(string code) => Assert.Equal(SplittableString.Regular, At(code));

    [Theory]
    [InlineData("var s = $\"abc|def\";")]
    [InlineData("var s = $\"a {x} b|c\";")]
    [InlineData("var s = $\"a {d[\"k\"]} b|c\";")]
    [InlineData("var s = $\"a {{ b|c\";")]
    [InlineData("var s = $\"a {new { X = 1 }.X} b|c\";")]
    public void Interpolated(string code) => Assert.Equal(SplittableString.Interpolated, At(code));

    [Theory]
    [InlineData("var s = \"abc\";|")]
    [InlineData("var s| = \"abc\";")]
    [InlineData("var s = @\"ab|c\";")]
    [InlineData("var s = $@\"ab|c\";")]
    [InlineData("var s = \"\"\"ab|c\"\"\";")]
    [InlineData("var s = \"a\\|nb\";")]
    [InlineData("var s = $\"a {x|} b\";")]
    [InlineData("var s = $\"a {d[\"k|\"]} b\";")]
    [InlineData("var s = $\"a {|{ b\";")]
    [InlineData("// \"ab|c\"")]
    [InlineData("/* \"ab|c\" */")]
    [InlineData("var c = '|\"';")]
    [InlineData("#error \"ab|c\"")]
    public void None(string code) => Assert.Equal(SplittableString.None, At(code));
}
