using System;
using System.Linq;
using System.Text;
using AvaloniaEdit.Document;
using AvaloniaEdit.Indentation.CSharp;

namespace AvaloniaEdit.Tests;

/// <summary>
/// CSharpIndentationStrategy.IndentLine carries on from saved states (every 200 lines) instead of reading from the top
/// (2026-12-24): after any edits, it must indent exactly as a fresh strategy that reads from the top does.
/// </summary>
public sealed class IndentationCheckpointTests
{
    private static string Code()
    {
        var code = new StringBuilder("namespace Demo\n{\n");
        for (var i = 0; i < 120; i++)
            code.Append($$"""
                    public class C{{i}}
                    {
                        /* block
                           comment { */
                        private string s = "{ not a brace";
                        public void M()
                        {
                            if (x)
                                y();
                            var f = Where(a =>
                                a > 1);
                        }
                    }

                """.Replace("\r\n", "\n"));
        return code.Append("}\n").ToString();
    }

    [Theory]
    [InlineData(61)]
    [InlineData(62)]
    public void CarryingOn_IndentsAsReadingFromTheTop(int seed)
    {
        var random = new Random(seed);
        var text = Code();
        var cachedDocument = new TextDocument(text);
        var freshDocument = new TextDocument(text);
        var cached = new CSharpIndentationStrategy { IndentationString = "    " };
        string[] pieces = ["{", "}", "\n", "// x", "\"", "/*", "*/", "(", ")", "@\"", "if (a)\n", "=>\n", "x;"];
        for (var round = 0; round < 1500; round++)
        {
            if (random.Next(3) > 0)
            {
                var offset = random.Next(cachedDocument.TextLength);
                var piece = pieces[random.Next(pieces.Length)];
                cachedDocument.Insert(offset, piece);
                freshDocument.Insert(offset, piece);
            }

            var lineNumber = random.Next(1, cachedDocument.LineCount + 1);
            cached.IndentLine(cachedDocument, cachedDocument.GetLineByNumber(lineNumber));
            new CSharpIndentationStrategy { IndentationString = "    " }.IndentLine(freshDocument, freshDocument.GetLineByNumber(lineNumber));
            Assert.True(freshDocument.Text == cachedDocument.Text,
                $"seed {seed} round {round} line {lineNumber}: '{cachedDocument.GetText(cachedDocument.GetLineByNumber(lineNumber))}' " +
                $"but reading from the top gives '{freshDocument.GetText(freshDocument.GetLineByNumber(lineNumber))}'");
        }
    }
}
