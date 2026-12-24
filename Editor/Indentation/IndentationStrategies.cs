using System;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Indentation;
using AvaloniaEdit.Indentation.CSharp;
using AXamlIDE.Services.CSharp;
using AXamlIDE.Services.Indentation;

namespace AXamlIDE.Editor.Indentation;

/// <summary>
/// Enter in AXAML: the new line goes one level inside its parent element (see <see cref="XamlIndentation"/>).
/// Enter between "&lt;Grid&gt;" and "&lt;/Grid&gt;" also moves the closing tag down a line, leaving the caret indented between.
/// </summary>
public sealed class XamlIndentationStrategy(TextArea textArea) : IIndentationStrategy
{
    public string IndentationString { get; set; } = "    ";

    public void IndentLine(TextDocument document, DocumentLine line)
    {
        var text = document.Text;
        var indent = XamlIndentation.IndentFor(text, line.Offset, IndentationString);
        if (XamlIndentation.IsBetweenEmptyTagPair(text, line.Offset))
            SmartIndent.SplitPair(textArea, line, closingIndent: indent, innerIndent: indent + IndentationString);
        else
            document.Replace(TextUtilities.GetLeadingWhitespace(document, line), indent);
    }

    public void IndentLines(TextDocument document, int beginLine, int endLine)
    {
        using (document.RunUpdate())
            for (var number = beginLine; number <= endLine; number++)
            {
                var line = document.GetLineByNumber(number);
                document.Replace(TextUtilities.GetLeadingWhitespace(document, line),
                    XamlIndentation.IndentFor(document.Text, line.Offset, IndentationString));
            }
    }
}

/// <summary>
/// Enter in C#: AvaloniaEdit's brace-aware <see cref="CSharpIndentationStrategy"/>, plus Enter between "{" and "}"
/// moving the "}" down a line, leaving the caret indented between, and Enter in a "///" comment continuing it on the
/// new line, and Enter inside a string splitting it in two joined by "+".
/// </summary>
public sealed class CSharpSmartIndentationStrategy(TextArea textArea, Func<bool> splitStrings) : IIndentationStrategy
{
    private readonly CSharpIndentationStrategy _braces = new();

    public string IndentationString
    {
        get => _braces.IndentationString;
        set => _braces.IndentationString = value;
    }

    public void IndentLine(TextDocument document, DocumentLine line)
    {
        if (ContinueDocComment(document, line) || SplitString(document, line))
            return;
        _braces.IndentLine(document, line);

        if (line.PreviousLine is { } previous
            && document.GetText(previous).TrimEnd().EndsWith('{')
            && document.GetText(line).TrimStart().StartsWith('}'))
        {
            var closingIndent = document.GetText(TextUtilities.GetLeadingWhitespace(document, line));
            SmartIndent.SplitPair(textArea, line, closingIndent, closingIndent + IndentationString);
        }
    }

    public void IndentLines(TextDocument document, int beginLine, int endLine)
        => _braces.IndentLines(document, beginLine, endLine);

    /// <summary>
    /// Enter just split a string (<c>"abc|def"</c>): the line above ends <c>"abc" +</c> and the new one starts
    /// <c>"def"</c> (<c>$"</c> for an interpolated string), one level in from the statement, or level with the line
    /// above when that's already a continued string. False when Enter wasn't inside a string that can be split
    /// (see <see cref="CSharpStringSplit"/>). Part of Enter's own change, so Ctrl+Z puts the string back whole.
    /// </summary>
    private bool SplitString(TextDocument document, DocumentLine line)
    {
        if (line.PreviousLine is not { } previous || textArea.Caret.Offset != line.Offset || !splitStrings())
            return false;
        // The text above, read into a pooled buffer rather than copied into a string on every Enter.
        var buffer = System.Buffers.ArrayPool<char>.Shared.Rent(Math.Max(1, previous.EndOffset));
        SplittableString kind;
        try
        {
            document.CopyTo(0, buffer, 0, previous.EndOffset);
            kind = CSharpStringSplit.KindAt(buffer.AsSpan(0, previous.EndOffset), previous.EndOffset);
        }
        finally
        {
            System.Buffers.ArrayPool<char>.Shared.Return(buffer);
        }
        if (kind == SplittableString.None)
            return false;

        var previousIndent = document.GetText(TextUtilities.GetLeadingWhitespace(document, previous));
        var previousText = document.GetText(previous).TrimStart();
        var continued = previousText.StartsWith('"') || previousText.StartsWith("$\"");
        var indent = continued ? previousIndent : previousIndent + IndentationString;
        var opening = kind == SplittableString.Interpolated ? "$\"" : "\"";

        document.Insert(previous.EndOffset, "\" +");
        // The rest of the string starts the line as it is (its spaces are the string's, not indentation).
        document.Insert(line.Offset, indent + opening);
        textArea.Caret.Offset = line.Offset + indent.Length + opening.Length;
        return true;
    }

    /// <summary>
    /// Enter just split or ended a "///" line (the caret is at the new line's start, which tells Enter apart from
    /// re-indenting a typed "}"): the new line gets the same indentation and "/// ", followed by whatever the
    /// split carried down. False when that's not the case.
    /// The "/// " goes in just after Enter's own change rather than inside it (Enter is one undo group), so Ctrl+Z
    /// takes back only the "/// " and keeps the new line.
    /// </summary>
    private bool ContinueDocComment(TextDocument document, DocumentLine line)
    {
        if (line.PreviousLine is not { } previous)
            return false;
        var previousIndent = TextUtilities.GetLeadingWhitespace(document, previous);
        var previousText = document.GetText(previousIndent.EndOffset, previous.EndOffset - previousIndent.EndOffset);
        if (!previousText.StartsWith("///") || previousText.StartsWith("////"))
            return false;
        var indent = TextUtilities.GetLeadingWhitespace(document, line);
        if (textArea.Caret.Offset > indent.EndOffset)
            return false;
        var indentText = document.GetText(previousIndent);
        document.Replace(indent, indentText);
        var at = line.Offset + indentText.Length;
        var length = document.TextLength;
        Dispatcher.UIThread.Post(() =>
        {
            // Only if nothing moved on in between (another key already handled, the tab switched).
            if (!ReferenceEquals(textArea.Document, document) || document.TextLength != length || textArea.Caret.Offset != at)
                return;
            document.Insert(at, "/// ");
            textArea.Caret.Offset = at + 4;
        }, DispatcherPriority.Send);
        return true;
    }
}

internal static class SmartIndent
{
    /// <summary>
    /// The line holds the closing half of a pair the caret was just between ("}" or "&lt;/Grid&gt;"): give the caret a line
    /// of its own at <paramref name="innerIndent"/>, and put the closing half on the next line at <paramref name="closingIndent"/>.
    /// </summary>
    public static void SplitPair(TextArea textArea, DocumentLine line, string closingIndent, string innerIndent)
    {
        var document = textArea.Document;
        var newLine = TextUtilities.GetNewLineFromDocument(document, line.LineNumber);
        document.Replace(TextUtilities.GetLeadingWhitespace(document, line), innerIndent + newLine + closingIndent);
        textArea.Caret.Offset = line.Offset + innerIndent.Length;
    }
}
