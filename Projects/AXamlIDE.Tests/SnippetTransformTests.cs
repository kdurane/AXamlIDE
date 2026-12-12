using System.Linq;
using AXamlIDE.Services.Snippets;
using Xunit;

namespace AXamlIDE.Tests;

public sealed class SnippetTransformTests
{
    private static string Apply(string transform, string input) => SnippetTransform.Parse(transform)!.Apply(input);

    [Theory]
    [InlineData("/(.*)/${1:/upcase}/", "name", "NAME")]
    [InlineData("/(.*)/${1:/downcase}/", "NAME", "name")]
    [InlineData("/(.*)/${1:/capitalize}/", "userName", "UserName")]
    [InlineData("/(.*)/${1:/pascalcase}/", "my-file name", "MyFileName")]
    [InlineData("/(.*)/${1:/camelcase}/", "My file", "myFile")]
    [InlineData("/^_?(.)(.*)$/${1:/upcase}$2/", "_userName", "UserName")]       // a field to its property
    [InlineData("/a/b/", "banana", "bbnana")]                                   // first match only
    [InlineData("/a/b/g", "banana", "bbnbnb")]                                  // every match
    [InlineData("/A/b/gi", "banana", "bbnbnb")]
    [InlineData("/(foo)?bar/${1:+yes}${1:-no}/", "bar", "no")]
    [InlineData("/(foo)?bar/${1:+yes}${1:-no}/", "foobar", "yesfoo")]
    [InlineData("/(foo)?bar/${1:?has:none}/", "foobar", "has")]
    [InlineData("/(foo)?bar/${1:?has:none}/", "bar", "none")]
    [InlineData("/(foo)?bar/${1:fallback}/", "bar", "fallback")]
    [InlineData("/\\./\\//g", "a.b.c", "a/b/c")]                                // escaped slashes in pattern and format
    [InlineData("/(/x/", "abc", "abc")]                                         // a broken pattern leaves the text alone
    public void Transforms(string transform, string input, string expected)
        => Assert.Equal(expected, Apply(transform, input));

    [Fact]
    public void A_field_transform_is_parsed()
    {
        var parts = SnippetBody.Parse("private ${1:int} _${2:name};\npublic $1 ${2/(.*)/${1:/capitalize}/}$0");
        var transformed = parts.OfType<SnippetField>().Single(field => field.Transform is not null);
        Assert.Equal(2, transformed.Index);
        Assert.Equal("Name", transformed.Transform!.Apply("name"));
    }

    [Fact]
    public void A_variable_transform_is_applied_in_the_preview()
        => Assert.Equal("class MainView",
            SnippetBody.Preview("class ${TM_FILENAME/(.*)\\..+$/$1/}", name => name == "TM_FILENAME" ? "MainView.cs" : null));

    [Fact]
    public void Clipboard_is_a_variable()
        => Assert.Equal("x = copied;", SnippetBody.Preview("x = $CLIPBOARD;", name => name == "CLIPBOARD" ? "copied" : null));
}
