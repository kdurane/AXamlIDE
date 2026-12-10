using AXamlIDE.Services.Git;

namespace AXamlIDE.Tests;

public sealed class DiffSideLayoutTests
{
    // As a TextDocument counts them: "a\nb\n" is three lines, the last one empty.
    private static (DiffSideLayout Left, DiffSideLayout Right) Layouts(string left, string right)
    {
        var diff = SideBySideDiff.Compare(left, right);
        var l = DiffSideLayout.Build(diff.Left, left.Split('\n').Length, left.Length == 0);
        var r = DiffSideLayout.Build(diff.Right, right.Split('\n').Length, right.Length == 0);
        var rows = System.Math.Max(l.RowCount, r.RowCount);
        return (l.PaddedTo(rows), r.PaddedTo(rows));
    }

    [Fact]
    public void Added_lines_leave_space_above_the_next_line_on_the_other_side()
    {
        var (left, right) = Layouts("a\nb\n", "a\nnew\nnew2\nb\n");

        Assert.Equal(2, left.SpaceAbove(2));   // "b" moves down past the two new lines
        Assert.Equal(0, right.SpaceAbove(2));
        Assert.Equal(DiffLineKind.Added, right.LineAt(2)?.Kind);
        Assert.Equal(right.RowOf(4), left.RowOf(2));   // the two "b"s are on the same row
        Assert.Equal(left.RowCount, right.RowCount);
    }

    [Fact]
    public void Removed_lines_at_the_end_leave_space_below_the_last_line()
    {
        var (left, right) = Layouts("a\nb\nc", "a");

        Assert.Equal(DiffLineKind.Removed, left.LineAt(3)?.Kind);
        Assert.Equal(2, right.SpaceBelow(1));
        Assert.Equal(0, right.SpaceBelow(0));
        Assert.Equal(left.RowCount, right.RowCount);
    }

    [Fact]
    public void An_empty_side_shows_its_one_line_in_place_of_the_first_filler()
    {
        var (left, right) = Layouts("", "one\ntwo\nthree");

        Assert.Equal(DiffLineKind.Filler, left.LineAt(1)?.Kind);
        Assert.Equal(0, left.SpaceAbove(1));
        Assert.Equal(3, left.RowCount);
        Assert.Equal(3, right.RowCount);
    }

    [Fact]
    public void Lines_past_the_diff_are_unchanged_and_rows_map_back_to_lines()
    {
        var layout = DiffSideLayout.Build(SideBySideDiff.Compare("x\ny", "x\nnew\ny").Left, 4, isEmpty: false);

        Assert.Null(layout.LineAt(4));
        Assert.Equal(1, layout.LineAtRow(0));
        Assert.Equal(2, layout.LineAtRow(1));   // the space above "y": the line after it
        Assert.Equal(2, layout.LineAtRow(2));
        Assert.Equal(4, layout.LineAtRow(99));
    }

    [Fact]
    public void A_shorter_side_is_padded_at_the_end()
    {
        var layout = DiffSideLayout.Plain(3).PaddedTo(5);
        Assert.Equal(2, layout.SpaceAtEnd);
        Assert.Equal(5, layout.RowCount);
    }
}
