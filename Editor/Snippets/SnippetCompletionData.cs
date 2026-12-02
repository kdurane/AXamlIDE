using System;
using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AXamlIDE.Services.Snippets;
using AXamlIDE.Views;

using AXamlIDE.Editor.CodeCompletion;

namespace AXamlIDE.Editor.Snippets;

/// <summary>A snippet in the completion list: its prefix, with a snippet icon; picking it inserts the snippet.</summary>
public sealed class SnippetCompletionData(SnippetDefinition snippet, string? filePath) : ISymbolCompletionData
{
    public IImage? Image => SymbolIconImages.For(IconKey);

    public string Label => snippet.Prefix;

    public string? LabelNote => null;

    public string? IconKey => "Icon.Symbol.Snippet";

    public string Text => snippet.Prefix;

    public object Content => snippet.Prefix;

    public object? Description =>
        $"{snippet.Name} (snippet)" + (snippet.Description.Length > 0 ? Environment.NewLine + snippet.Description : "")
        + Environment.NewLine + Environment.NewLine + SnippetBody.Preview(snippet.Body);

    /// <summary>Below the language server's items: a snippet is only picked first when its prefix is typed in full.</summary>
    public double Priority => -1_000_000;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        var start = completionSegment.Offset;
        // An AXAML element snippet brings its own '<'.
        if (snippet.Body.StartsWith('<') && start > 0 && textArea.Document.GetCharAt(start - 1) == '<')
            start--;
        textArea.Caret.Offset = completionSegment.EndOffset;
        SnippetInserter.Insert(textArea, snippet, start, filePath);
    }
}
