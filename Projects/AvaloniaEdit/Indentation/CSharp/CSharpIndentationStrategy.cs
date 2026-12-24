// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using AvaloniaEdit.Document;

namespace AvaloniaEdit.Indentation.CSharp
{
    /// <summary>
    /// Smart indentation for C#.
    /// </summary>
    public class CSharpIndentationStrategy : DefaultIndentationStrategy
    {
        /// <summary>
        /// Creates a new CSharpIndentationStrategy.
        /// </summary>
        public CSharpIndentationStrategy()
        {
        }

        /// <summary>
        /// Creates a new CSharpIndentationStrategy and initializes the settings using the text editor options.
        /// </summary>
        public CSharpIndentationStrategy(TextEditorOptions options)
        {
            IndentationString = options.IndentationString;
        }

        /// <summary>
        /// Gets/Sets the indentation string.
        /// </summary>
        public string IndentationString
        {
            get;
            set
            {
                if (string.IsNullOrEmpty(value))
                    throw new ArgumentException("Indentation string must not be null or empty");
                field = value;
            }
        } = "\t";

        /// <summary>
        /// Performs indentation using the specified document accessor.
        /// </summary>
        /// <param name="document">Object used for accessing the document line-by-line</param>
        /// <param name="keepEmptyLines">Specifies whether empty lines should be kept</param>
        public void Indent(IDocumentAccessor document, bool keepEmptyLines)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            var settings = new IndentationSettings
            {
                IndentString = IndentationString,
                LeaveEmptyLines = keepEmptyLines
            };

            var r = new IndentationReformatter();
            r.Reformat(document, settings);
        }

        // AXamlIDE: the reformatter works out a line's indentation by reading every line above it, so Enter got slower
        // the further down a file it was (15 ms at line 6,000 of 12,000). Its state is saved every CheckpointEvery lines
        // on the way, and the next Enter carries on from the nearest saved line above that no edit since has touched.
        private const int CheckpointEvery = 200;
        private sealed record Checkpoint(int Line, int Offset, IndentationReformatter.State State);
        private readonly List<Checkpoint> _checkpoints = new();
        private TextDocument _checkpointsDocument;
        private ITextSourceVersion _checkpointsVersion;
        private string _checkpointsIndent;

        /// <inheritdoc cref="IIndentationStrategy.IndentLine"/>
        public override void IndentLine(TextDocument document, DocumentLine line)
        {
            var lineNr = line.LineNumber;
            var settings = new IndentationSettings { IndentString = IndentationString, LeaveEmptyLines = false };
            var reformatter = new IndentationReformatter();
            var start = Resume(document, lineNr, reformatter);
            var acc = new TextDocumentAccessor(document, start, lineNr, lineNr);
            var insertAt = _checkpoints.FindIndex(c => c.Line > lineNr);
            if (insertAt < 0)
                insertAt = _checkpoints.Count;
            while (acc.MoveNext())
            {
                // Saved only above the line being indented: those lines are read, not changed, as every run reads them.
                var number = acc.LineNumber;
                if (number < lineNr && number > start && number % CheckpointEvery == 0)
                    _checkpoints.Insert(insertAt++, new Checkpoint(number, document.GetLineByNumber(number).Offset, reformatter.Save()));
                reformatter.Step(acc, settings);
            }
            _checkpointsVersion = document.Version;

            var t = acc.Text;
            if (t.Length == 0)
            {
                // use AutoIndentation for new lines in comments / verbatim strings.
                base.IndentLine(document, line);
            }
        }

        /// <summary>
        /// Where the run for <paramref name="lineNr"/> starts: the nearest saved line at or above it, its state put into
        /// <paramref name="reformatter"/>, or line 1 with a fresh one. Saved lines below an edit made since are dropped
        /// (an edit at or after a line's start doesn't change what's above it).
        /// </summary>
        private int Resume(TextDocument document, int lineNr, IndentationReformatter reformatter)
        {
            if (!ReferenceEquals(document, _checkpointsDocument) || _checkpointsIndent != IndentationString
                || _checkpointsVersion is null || !_checkpointsVersion.BelongsToSameDocumentAs(document.Version))
            {
                _checkpoints.Clear();
                _checkpointsDocument = document;
                _checkpointsIndent = IndentationString;
            }
            else if (_checkpointsVersion.CompareAge(document.Version) != 0)
            {
                var firstChange = int.MaxValue;
                foreach (var change in _checkpointsVersion.GetChangesTo(document.Version))
                    firstChange = Math.Min(firstChange, change.Offset);
                _checkpoints.RemoveAll(checkpoint => firstChange < checkpoint.Offset);
            }

            for (var index = _checkpoints.Count - 1; index >= 0; index--)
            {
                if (_checkpoints[index].Line <= lineNr)
                {
                    reformatter.Restore(_checkpoints[index].State);
                    return _checkpoints[index].Line;
                }
            }
            reformatter.Init();
            return 1;
        }

        /// <inheritdoc cref="IIndentationStrategy.IndentLines"/>
        public override void IndentLines(TextDocument document, int beginLine, int endLine)
        {
            Indent(new TextDocumentAccessor(document, beginLine, endLine), true);
        }
    }
}
