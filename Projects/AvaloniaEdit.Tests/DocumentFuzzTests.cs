using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AvaloniaEdit.Document;

namespace AvaloniaEdit.Tests;

/// <summary>
/// Random edits on a TextDocument and on a plain string side by side: the text, the lines (with every kind of line
/// break, split and joined by edits), and undo/redo must always agree with the string.
/// </summary>
public sealed class DocumentFuzzTests
{
    private static readonly string[] Pieces = ["a", "bc", "\n", "\r", "\r\n", "x\ny", "\r\r\n", "\n\r", "tab\t", "ünï", "😀", "", "line\r\nline"];

    private static string RandomText(Random random, int pieces)
    {
        var text = new StringBuilder();
        for (var i = 0; i < pieces; i++)
            text.Append(Pieces[random.Next(Pieces.Length)]);
        return text.ToString();
    }

    /// <summary>The lines of a text as AvaloniaEdit defines them: split at \r\n, \r or \n.</summary>
    private static List<(int Offset, int Length, int DelimiterLength)> Lines(string text)
    {
        var lines = new List<(int, int, int)>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                lines.Add((start, i - start, 2));
                i++;
                start = i + 1;
            }
            else if (text[i] is '\r' or '\n')
            {
                lines.Add((start, i - start, 1));
                start = i + 1;
            }
        }
        lines.Add((start, text.Length - start, 0));
        return lines;
    }

    private static void AssertSame(TextDocument document, string expected, string context)
    {
        Assert.True(expected == document.Text, $"{context}: text differs");
        Assert.Equal(expected.Length, document.TextLength);
        var lines = Lines(expected);
        Assert.True(lines.Count == document.LineCount, $"{context}: {document.LineCount} lines, expected {lines.Count}");
        for (var n = 1; n <= lines.Count; n++)
        {
            var line = document.GetLineByNumber(n);
            var (offset, length, delimiter) = lines[n - 1];
            Assert.True(offset == line.Offset && length == line.Length && delimiter == line.DelimiterLength,
                $"{context}: line {n} is ({line.Offset},{line.Length},{line.DelimiterLength}), expected ({offset},{length},{delimiter})");
            Assert.Same(line, document.GetLineByOffset(offset));
            Assert.Same(line, document.GetLineByOffset(offset + length));
            Assert.Equal(n, line.LineNumber);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomEdits_KeepTextAndLinesRight(int seed)
    {
        var random = new Random(seed);
        var expected = RandomText(random, 30);
        var document = new TextDocument(expected);
        AssertSame(document, expected, "start");
        for (var step = 0; step < 1500; step++)
        {
            var offset = random.Next(expected.Length + 1);
            var length = random.Next(Math.Min(8, expected.Length - offset) + 1);
            var insert = RandomText(random, random.Next(4));
            document.Replace(offset, length, insert);
            expected = expected.Remove(offset, length).Insert(offset, insert);
            AssertSame(document, expected, $"seed {seed} step {step} Replace({offset},{length},{Show(insert)})");
        }
    }

    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    public void UndoAndRedo_GoBackToEachText(int seed)
    {
        var random = new Random(seed);
        var document = new TextDocument(RandomText(random, 20));
        var history = new List<string> { document.Text };
        var changes = 0;
        document.Changed += (_, _) => changes++;
        for (var step = 0; step < 300; step++)
        {
            var offset = random.Next(document.TextLength + 1);
            var length = random.Next(Math.Min(6, document.TextLength - offset) + 1);
            changes = 0;
            if (random.Next(4) == 0)
            {
                // several edits in one undo step
                using (document.RunUpdate())
                {
                    document.Replace(offset, length, RandomText(random, 2));
                    document.Insert(random.Next(document.TextLength + 1), RandomText(random, 2));
                }
            }
            else
                document.Replace(offset, length, RandomText(random, random.Next(3)));
            // empty-for-empty makes no change and so no undo step (same-for-same does make one)
            if (changes > 0)
                history.Add(document.Text);
        }

        for (var back = history.Count - 2; back >= 0; back--)
        {
            Assert.True(document.UndoStack.CanUndo, $"seed {seed}: undo to {back}");
            document.UndoStack.Undo();
            AssertSame(document, history[back], $"seed {seed}: after undoing to {back}");
        }
        Assert.False(document.UndoStack.CanUndo);
        for (var forward = 1; forward < history.Count; forward++)
        {
            Assert.True(document.UndoStack.CanRedo, $"seed {seed}: redo to {forward}");
            document.UndoStack.Redo();
            AssertSame(document, history[forward], $"seed {seed}: after redoing to {forward}");
        }
        Assert.False(document.UndoStack.CanRedo);
    }

    private static string Show(string text) => "\"" + text.Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
}
