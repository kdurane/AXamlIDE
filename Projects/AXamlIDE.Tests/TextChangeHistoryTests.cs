using AXamlIDE.Services.Lsp;
using Xunit;

namespace AXamlIDE.Tests;

public class TextChangeHistoryTests
{
    private static ContentChange Insert(int line, int character, string text) => new(line, character, line, character, text);

    [Fact]
    public void Edits_before_a_range_move_it_and_edits_after_leave_it()
    {
        var range = (2, 4, 2, 9);
        // Typing on the same line before it, a new line above it, and typing after it.
        Assert.Equal<(int, int, int, int)?>((2, 7, 2, 12), TextChangeHistory.Map(range, [Insert(2, 0, "abc")]));
        Assert.Equal<(int, int, int, int)?>((3, 4, 3, 9), TextChangeHistory.Map(range, [Insert(0, 5, "\n")]));
        Assert.Equal<(int, int, int, int)?>((2, 4, 2, 9), TextChangeHistory.Map(range, [Insert(2, 12, "x"), Insert(5, 0, "y\nz")]));
    }

    [Fact]
    public void Line_breaks_and_deletions_before_a_range_carry_it_with_them()
    {
        var range = (2, 4, 2, 9);
        // Enter in the middle of line 2 before it: it moves to line 3, two columns in from where the break left it.
        Assert.Equal<(int, int, int, int)?>((3, 2, 3, 7), TextChangeHistory.Map(range, [Insert(2, 2, "\r\n")]));
        // Lines 0-1 joined (delete from the end of line 0 to the start of line 2): it moves up two lines.
        Assert.Equal<(int, int, int, int)?>((0, 10, 0, 15), TextChangeHistory.Map(range, [new ContentChange(0, 6, 2, 0, "")]));
        // Several edits apply in order, each against the text the previous one left.
        Assert.Equal<(int, int, int, int)?>((2, 5, 2, 10), TextChangeHistory.Map(range, [Insert(2, 0, "ab"), new ContentChange(2, 0, 2, 1, "")]));
    }

    [Fact]
    public void A_range_an_edit_touches_is_dropped()
    {
        var range = (2, 4, 2, 9);
        Assert.Null(TextChangeHistory.Map(range, [Insert(2, 6, "x")]));     // inside
        Assert.Null(TextChangeHistory.Map(range, [Insert(2, 9, "x")]));     // at its end
        Assert.Null(TextChangeHistory.Map(range, [Insert(2, 4, "x")]));     // at its start
        Assert.Null(TextChangeHistory.Map(range, [new ContentChange(1, 0, 2, 5, "")]));   // deleted across it
    }

    [Fact]
    public void Changes_since_a_version_include_sent_and_unsent_edits_until_too_old()
    {
        var history = new TextChangeHistory();
        var first = Insert(0, 0, "a");
        var second = Insert(0, 1, "b");
        var third = Insert(0, 2, "c");

        history.Add(first);
        history.Sent(2);
        history.Add(second);
        history.Sent(3);
        history.Add(third);

        Assert.Equal([first, second, third], history.ChangesSince(1));
        Assert.Equal([second, third], history.ChangesSince(2));
        Assert.Equal([third], history.ChangesSince(3));
        Assert.Null(history.ChangesSince(4));

        for (var version = 4; version < 4 + TextChangeHistory.MaxVersions; version++)
            history.Sent(version);
        Assert.Null(history.ChangesSince(1));
    }
}
