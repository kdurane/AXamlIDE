using AXamlIDE.Services.Navigation;

namespace AXamlIDE.Tests;

public sealed class StickyHeadersTests
{
    // class 1-100, method A 10-40, if inside A 20-30, method B 50-90
    private static readonly StickyRange[] Ranges = [new(1, 100), new(10, 40), new(20, 30), new(50, 90)];

    [Fact]
    public void AtTheTop_NothingPinned() => Assert.Empty(StickyHeaders.Compute(Ranges, 1, 5));

    [Fact]
    public void InsideTheClass_ClassPinned() => Assert.Equal([1], StickyHeaders.Compute(Ranges, 5, 5));

    [Fact]
    public void InsideTheIf_AllThreeStack() => Assert.Equal([1, 10, 20], StickyHeaders.Compute(Ranges, 22, 5));

    [Fact]
    public void StopsAtTheLimit() => Assert.Equal([1, 10], StickyHeaders.Compute(Ranges, 22, 2));

    [Fact]
    public void BlockEndingUnderThePinnedLines_DropsOff()
        // top 28: class and A pin (probe 30), the if ends on line 30 so it no longer shows
        => Assert.Equal([1, 10], StickyHeaders.Compute(Ranges, 28, 5));

    [Fact]
    public void SiblingMethod_ReplacesTheFirst() => Assert.Equal([1, 50], StickyHeaders.Compute(Ranges, 60, 5));

    [Theory]
    [InlineData(3, 2)]   // brace on its own line: the signature above it
    [InlineData(2, 2)]
    [InlineData(5, 3)]   // a blank line is skipped; the nearest line with text is taken, whatever it is
    public void HeaderLine_SkipsALoneBrace(int start, int expected)
    {
        string[] lines = ["", "void M()", "{", "", "{"];
        Assert.Equal(expected, StickyHeaders.HeaderLine(line => lines[line - 1], start));
    }
}
