using System;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AXamlIDE.CompletionEngine.Completion;
using AXamlIDE.Services.Lsp;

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
        var start = completionSegment.Offset;
        var insertText = completion.InsertText;
        // Committed by typing a space: that space goes in too, so "Binding " mustn't bring its own
        if (insertionRequestEventArgs is TextInputEventArgs { Text: " " } && insertText.EndsWith(' '))
            insertText = insertText[..^1];
        textArea.Document.Replace(start, completionSegment.Length, insertText);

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

        if (ShouldInsertElementPair(textArea, start, insertionRequestEventArgs))
        {
            var closingTag = $"</{completion.InsertText}>";
            textArea.Document.Insert(caret, ">" + closingTag);
            caret++;
        }

        textArea.Caret.Offset = Math.Clamp(caret, 0, textArea.Document.TextLength);
        if (completion.TriggerCompletionAfterInsert)
            triggerCompletion?.Invoke();
    }

    private bool ShouldInsertElementPair(TextArea textArea, int start, EventArgs insertionRequestEventArgs)
        => completion is { Kind: CompletionKind.Class, RecommendedCursorOffset: null }
           && string.Equals(completion.InsertText, completion.DisplayText, StringComparison.Ordinal)
           && completion.InsertText.Length > 0
           && completion.InsertText[0] is not ('/' or '!')
           && (start == 0 || textArea.Document.GetCharAt(start - 1) == '<')
           && insertionRequestEventArgs is not TextInputEventArgs { Text: ">" };
}
