using System;
using AXamlIDE.Services.Typing;

namespace AXamlIDE.Tests;

public sealed class LineEditsTests
{
    /// <summary>
    /// Runs <paramref name="edit"/> on <paramref name="before"/>, where '[' is the anchor and '|' the caret ('|' alone
    /// for a plain caret), and writes the result the same way.
    /// </summary>
    private static string Run(Func<string, int, int, LineEdit?> edit, string before)
    {
        var caret = before.Replace("[", "").IndexOf('|');
        var anchor = before.Contains('[') ? before.Replace("|", "").IndexOf('[') : caret;
        var text = before.Replace("[", "").Replace("|", "");
        var result = edit(text, anchor, caret);
        if (result is null)
            return "(none)";
        var after = text[..result.Offset] + result.Text + text[(result.Offset + result.Length)..];
        if (result.Anchor == result.Caret)
            return after.Insert(result.Caret, "|");
        return result.Anchor < result.Caret
            ? after.Insert(result.Caret, "|").Insert(result.Anchor, "[")
            : after.Insert(result.Anchor, "[").Insert(result.Caret, "|");
    }

    [Theory]
    [InlineData("a\nb|b\nc", "b|b\na\nc")]
    [InlineData("a|a\nb", "(none)")]
    [InlineData("a\n[b\nc|\nd", "[b\nc|\na\nd")]
    [InlineData("a\n[b\n|c", "[b\n|a\nc")]            // ends at a line start: that line stays
    [InlineData("a\r\nb|\r\nc", "b|\r\na\r\nc")]
    [InlineData("a\nb|", "b|\na")]
    public void MoveUp(string before, string expected) => Assert.Equal(expected, Run(LineEdits.MoveUp, before));

    [Theory]
    [InlineData("a|\nb\nc", "b\na|\nc")]
    [InlineData("a\nb|", "(none)")]
    [InlineData("[a\nb|\nc", "c\n[a\nb|")]
    [InlineData("a|\r\nb", "b\r\na|")]
    [InlineData("a\n[b\n|c", "a\nc\n[b|")]
    public void MoveDown(string before, string expected) => Assert.Equal(expected, Run(LineEdits.MoveDown, before));

    [Theory]
    [InlineData("a|b\nc", "ab\na|b\nc")]
    [InlineData("ab|", "ab\nab|")]
    [InlineData("x\r\nab|", "x\r\nab\r\nab|")]
    [InlineData("x [ab| y", "x ab[ab| y")]                // inside one line: the selection itself
    [InlineData("[a\nb|\nc", "a\nb\n[a\nb|\nc")]
    public void Duplicate(string before, string expected) => Assert.Equal(expected, Run(LineEdits.Duplicate, before));

    [Theory]
    [InlineData("aaa\nb|bb\nccc", "aaa\nc|cc")]
    [InlineData("aaa\nbb|b", "aa|a")]
    [InlineData("on|ly", "|")]
    [InlineData("a\n[b\nc|\nd", "a\nd|")]
    [InlineData("a\r\nb|\r\nc", "a\r\nc|")]
    [InlineData("long line\nx|", "l|ong line")]
    public void Delete(string before, string expected) => Assert.Equal(expected, Run(LineEdits.Delete, before));

    [Theory]
    [InlineData("a|b\n    c\nd", "ab| c\nd")]
    [InlineData("ab  |\n\tc", "ab| c")]
    [InlineData("ab|\n\nc", "ab|\nc")]
    [InlineData("ab|", "(none)")]
    [InlineData("[a\n  b\n  c|\nd", "[a b c|\nd")]
    [InlineData("a|\r\n  b", "a| b")]
    public void Join(string before, string expected) => Assert.Equal(expected, Run(LineEdits.Join, before));

    [Theory]
    [InlineData("var my|Name = 1;", "var MY|NAME = 1;")]
    [InlineData("[abc| def", "[ABC| def")]
    [InlineData("a | b", "(none)")]
    [InlineData("ALREADY|", "(none)")]
    public void ToUpper(string before, string expected) => Assert.Equal(expected, Run(LineEdits.ToUpper, before));

    [Fact]
    public void ToLower_KeepsSelectionDirection() => Assert.Equal("|abc[ x", Run(LineEdits.ToLower, "|ABC[ x"));
}
