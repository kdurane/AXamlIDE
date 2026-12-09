using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Tests;

public sealed class XamlTagClosingTests
{
    /// <summary>Whether the tag just before '|' (its '>' just typed) is already closed.</summary>
    private static bool Closed(string textWithCaret, string tagName)
    {
        var caret = textWithCaret.IndexOf('|');
        return XamlTagClosing.HasEndTag(textWithCaret.Remove(caret, 1), caret, tagName);
    }

    [Fact]
    public void A_retyped_gt_finds_the_end_tag_past_the_content()
        => Assert.True(Closed("""
            <StackPanel>
                <Grid>|
                    <Button Content="a > b" />
                    <Grid><TextBlock /></Grid>
                    <!-- </StackPanel> -->
                </Grid>
            </StackPanel>
            """, "Grid"));

    [Fact]
    public void A_new_element_is_not_closed_by_its_parent()
        => Assert.False(Closed("""
            <StackPanel>
                <Grid>|
                <Button />
            </StackPanel>
            """, "Grid"));

    [Fact]
    public void A_new_Grid_in_a_Grid_is_not_closed_by_the_outer_end_tag()
        => Assert.False(Closed("""
            <Grid>
                <Grid>|
            </Grid>
            """, "Grid"));

    [Fact]
    public void An_end_tag_on_the_same_line_counts()
        => Assert.True(Closed("<Grid><Grid>|text</Grid></Grid>", "Grid"));

    [Fact]
    public void At_the_end_of_the_text_it_is_not_closed()
        => Assert.False(Closed("<StackPanel>\n    <Grid>|", "Grid"));

    [Theory]
    [InlineData("<Grid/></Grid>", 6, "Grid", 7, 7)]
    [InlineData("<Grid/>\n    </Grid >", 6, "Grid", 7, 13)]
    public void An_empty_elements_end_tag_is_found(string text, int gt, string tag, int start, int length)
        => Assert.Equal((start, length), XamlTagClosing.EmptyEndTagAfter(text, gt, tag));

    [Theory]
    [InlineData("<Grid/><Button /></Grid>")]
    [InlineData("<Grid/>text</Grid>")]
    [InlineData("<Grid/></Border>")]
    public void A_non_empty_element_keeps_its_end_tag(string text)
        => Assert.Null(XamlTagClosing.EmptyEndTagAfter(text, 6, "Grid"));

    /// <summary>The name paired with the tag name at '|' (in it or at one of its ends), or null.</summary>
    private static string? Paired(string textWithCaret)
    {
        var caret = textWithCaret.IndexOf('|');
        var text = textWithCaret.Remove(caret, 1);
        return XamlTagClosing.TagNameAt(text, caret, caret) is { } name
               && XamlTagClosing.PairedTagName(text, name.Start, name.Length, name.IsEnd) is { } other
            ? text.Substring(other.Start, other.Length) + "@" + other.Start
            : null;
    }

    [Fact]
    public void A_start_tag_finds_its_end_tag_past_the_content()
        => Assert.Equal("TextBlock@40", Paired("<Text|Block Margin=\"4\"> a <Run>b</Run> </TextBlock>"));

    [Fact]
    public void An_end_tag_finds_its_start_tag_past_the_content()
        => Assert.Equal("Grid@9", Paired("<Border><Grid><Grid /><Grid>a</Grid></Grid|></Border>"));

    [Fact]
    public void An_end_tag_lined_up_under_the_start_tag_is_found()
        => Assert.Equal("Grid@24", Paired("<Grid|>\n    <Button />\n</Grid>\n"));

    [Fact]
    public void A_parents_end_tag_is_left_alone()
        => Assert.Null(Paired("<Grid>\n    <Grid|>\n</Grid>"));

    [Fact]
    public void A_self_closing_or_unfinished_tag_has_no_pair()
    {
        Assert.Null(Paired("<Grid| /></Grid>"));
        Assert.Null(Paired("<StackPanel>\n    <Gri|\n</StackPanel>"));
    }

    [Fact]
    public void An_attribute_or_content_is_not_a_tag_name()
    {
        Assert.Null(Paired("<Grid Mar|gin=\"4\"></Grid>"));
        Assert.Null(Paired("<Grid>te|xt</Grid>"));
    }

    [Fact]
    public void An_emptied_end_tag_name_is_still_a_tag_name()
        => Assert.Equal((8, 0, true), XamlTagClosing.TagNameAt("<Grid></>", 8, 8));
}
