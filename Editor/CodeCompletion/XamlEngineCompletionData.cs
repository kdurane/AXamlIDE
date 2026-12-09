using System;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AXamlIDE.CompletionEngine.Completion;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Editor.CodeCompletion;

public sealed class XamlEngineCompletionData(Completion completion, Action? triggerCompletion = null) : ISymbolCompletionData
{
    public IImage? Image => SymbolIconImages.For(IconKey);
    public string Label => completion.DisplayText;
    public string? LabelNote => null;
    public string? IconKey => SymbolIcons.ForXamlKind(completion.Kind);
    public string Text => completion.DisplayText;
    public object Content => completion.DisplayText;
    public object Description => completion.Description;
    public double Priority => -completion.Priority;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        var document = textArea.Document;
        using var _ = document.RunUpdate();   // one undo step, the end tag's rename included

        var start = completionSegment.Offset;
        var replaceLength = completionSegment.Length;
        var insertText = completion.InsertText;
        // Committed by typing a space: that space goes in too, so "Binding " mustn't bring its own
        if (insertionRequestEventArgs is TextInputEventArgs { Text: " " } && insertText.EndsWith(' '))
            insertText = insertText[..^1];

        // An element name in a start tag that's already written (<TextBlock>...</TextBlock> being changed to
        // SelectableTextBlock): the whole name is replaced and no new end tag added (the linked tag editing renames the
        // end tag along with it).
        var existingTag = false;
        if (IsElementName(document, start))
        {
            var nameEnd = start + replaceLength;
            while (nameEnd < document.TextLength && NameChars.IsNameChar(document.GetCharAt(nameEnd)))
                nameEnd++;
            if (XamlTagClosing.StartTagEnd(document.Text, nameEnd) >= 0)
            {
                existingTag = true;
                replaceLength = nameEnd - start;
            }
        }
        document.Replace(start, replaceLength, insertText);

        var caret = start + insertText.Length;
        if (completion.DeleteTextOffset is { } deleteOffset)
        {
            var deleteStart = caret + deleteOffset;
            var deleteLength = Math.Abs(deleteOffset);
            if (deleteLength > 0 && deleteStart >= 0 && deleteStart + deleteLength <= textArea.Document.TextLength)
            {
                textArea.Document.Remove(deleteStart, deleteLength);
                if (deleteOffset < 0)
                    caret = deleteStart;
            }
        }

        if (completion.RecommendedCursorOffset is { } cursorOffset)
            caret = start + Math.Clamp(cursorOffset, 0, insertText.Length);

        if (!existingTag && IsElementName(document, start) && insertionRequestEventArgs is not TextInputEventArgs { Text: ">" })
        {
            var closingTag = $"</{completion.InsertText}>";
            textArea.Document.Insert(caret, ">" + closingTag);
            caret++;
        }

        textArea.Caret.Offset = Math.Clamp(caret, 0, textArea.Document.TextLength);
        if (completion.TriggerCompletionAfterInsert)
            triggerCompletion?.Invoke();
    }

    /// <summary>The completion is an element name going straight after a '&lt;'.</summary>
    private bool IsElementName(TextDocument document, int start)
        => completion is { Kind: CompletionKind.Class, RecommendedCursorOffset: null, DeleteTextOffset: null or 0 }
           && string.Equals(completion.InsertText, completion.DisplayText, StringComparison.Ordinal)
           && completion.InsertText.Length > 0
           && completion.InsertText[0] is not ('/' or '!')
           && start > 0 && document.GetCharAt(start - 1) == '<';

}
