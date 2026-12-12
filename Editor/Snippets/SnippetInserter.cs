using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Snippets;
using AXamlIDE.Services.Snippets;
using AXamlIDE.Services.Workspace;
using AXamlIDE.Shell;

namespace AXamlIDE.Editor.Snippets;

/// <summary>
/// Inserts a <see cref="SnippetDefinition"/> with AvaloniaEdit's snippet engine: the fields are highlighted and Tab /
/// Shift+Tab move between them, a field used twice is typed in both places, Enter or Escape finishes (Enter leaves the
/// caret at $0). Multi-line bodies are indented like the line they go on, and \t becomes the file's indent unit.
/// </summary>
public static class SnippetInserter
{
    /// <summary>
    /// Replaces <paramref name="start"/>..caret (the typed prefix, if any) with the snippet. A selection becomes
    /// $TM_SELECTED_TEXT (Insert Snippet with text selected surrounds it).
    /// </summary>
    public static void Insert(TextArea textArea, SnippetDefinition definition, int start, string? filePath)
    {
        var caret = textArea.Caret.Offset;
        if (start < caret)
        {
            textArea.Document.Remove(start, caret - start);
            textArea.Caret.Offset = start;
        }
        if (FileKinds.IsCSharp(filePath))
            definition = WithoutTypedModifiers(definition, textArea.Document, start);
        if (definition.Body.Contains("CLIPBOARD", StringComparison.Ordinal))
            InsertWithClipboardAsync(textArea, definition, filePath).Forget();
        else
            Build(definition, filePath, textArea.Options.IndentationString, clipboard: null).Insert(textArea);
    }

    /// <summary>$CLIPBOARD: the clipboard's text is read first (it can only be read asynchronously), then the snippet goes in.</summary>
    private static async Task InsertWithClipboardAsync(TextArea textArea, SnippetDefinition definition, string? filePath)
    {
        string? clipboard = null;
        try
        {
            if (Avalonia.Controls.TopLevel.GetTopLevel(textArea)?.Clipboard is { } board)
                clipboard = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(board);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // No clipboard text: the variable's default is used.
        }
        Build(definition, filePath, textArea.Options.IndentationString, clipboard).Insert(textArea);
    }

    private static readonly HashSet<string> Modifiers =
    [
        "public", "private", "protected", "internal", "file", "static", "sealed", "abstract", "partial", "readonly",
        "virtual", "override", "async", "unsafe", "required", "extern", "volatile"
    ];

    /// <summary>
    /// "private sealed cla" + the class snippet gives "private sealed class X", not "private sealed public class X":
    /// when only modifiers come before the snippet on its line, the ones the snippet starts with are dropped
    /// (the typed ones win, as with Rider's templates).
    /// </summary>
    private static SnippetDefinition WithoutTypedModifiers(SnippetDefinition definition, AvaloniaEdit.Document.TextDocument document, int start)
    {
        var line = document.GetLineByOffset(start);
        var typed = document.GetText(line.Offset, start - line.Offset).Split(' ', '\t', StringSplitOptions.RemoveEmptyEntries);
        if (typed.Length == 0 || !typed.All(Modifiers.Contains))
            return definition;

        // Peel "public " (one word and its space) off the front of the body while it's a modifier.
        var body = definition.Body;
        while (true)
        {
            var space = body.IndexOf(' ');
            if (space <= 0 || !Modifiers.Contains(body[..space]))
                break;
            body = body[(space + 1)..];
        }
        return definition with { Body = body };
    }

    private static Snippet Build(SnippetDefinition definition, string? filePath, string indent, string? clipboard)
    {
        var parts = SnippetBody.Parse(definition.Body, name => Variable(name, filePath, clipboard));

        // One field per index, typed in where it first appears untransformed; its default may come from a later
        // occurrence ($1 ... ${1:name}), as in VS Code. Other occurrences follow it (changed, if they have a transform).
        var fields = new Dictionary<int, SnippetFieldElement>();
        var typedAt = new Dictionary<int, SnippetField>();
        foreach (var field in parts.OfType<SnippetField>())
        {
            if (field.Transform is not null || typedAt.ContainsKey(field.Index))
                continue;
            typedAt[field.Index] = field;
            var text = parts.OfType<SnippetField>().FirstOrDefault(f => f.Index == field.Index && f.Default.Length > 0)?.Default ?? "";
            fields[field.Index] = new SnippetFieldElement { Text = text };
        }

        var snippet = new Snippet();
        var lastText = "";
        foreach (var part in parts)
        {
            switch (part)
            {
                case SnippetText text:
                    snippet.Elements.Add(new SnippetTextElement { Text = text.Text.Replace("\t", indent) });
                    lastText = text.Text;
                    continue;
                case SnippetField field when ReferenceEquals(typedAt.GetValueOrDefault(field.Index), field):
                    snippet.Elements.Add(fields[field.Index]);
                    break;
                case SnippetField { Transform: { } transform } field when fields.TryGetValue(field.Index, out var target):
                    snippet.Elements.Add(new TransformedElement(transform) { TargetElement = target });
                    break;
                case SnippetField field when fields.TryGetValue(field.Index, out var target):
                    snippet.Elements.Add(new SnippetBoundElement { TargetElement = target });
                    break;
                case SnippetEnd:
                    snippet.Elements.Add(new SnippetCaretElement());
                    break;
                case SnippetVariable { Name: "TM_SELECTED_TEXT" or "SELECTION" }:
                    // Indented by the tabs before it on its line, so a selected block moves into the body.
                    var line = lastText[(lastText.LastIndexOf('\n') + 1)..];
                    snippet.Elements.Add(new SelectionElement(line.All(c => c == '\t') ? string.Concat(Enumerable.Repeat(indent, line.Length)) : ""));
                    break;
                case SnippetVariable variable:
                    snippet.Elements.Add(new SnippetTextElement { Text = variable.Text(Variable(variable.Name, filePath, clipboard)) });
                    break;
            }
            lastText = "";
        }
        return snippet;
    }

    /// <summary>${1/pattern/format/}: field 1's text as it's typed, changed by the transform.</summary>
    private sealed class TransformedElement(SnippetTransform transform) : SnippetBoundElement
    {
        public override string ConvertText(string input) => transform.Apply(input);
    }

    /// <summary>
    /// $TM_SELECTED_TEXT: the selection, its later lines indented by <paramref name="indent"/> more (AvaloniaEdit's
    /// SnippetSelectionElement does the same with the editor's tab setting, not the file's).
    /// </summary>
    private sealed class SelectionElement(string indent) : SnippetElement
    {
        public override void Insert(InsertionContext context)
        {
            var text = context.SelectedText.TrimStart(' ', '\t').Replace(context.LineTerminator, context.LineTerminator + indent);
            context.Document.Insert(context.InsertionPosition, text);
            context.InsertionPosition += text.Length;
        }
    }

    /// <summary>VS Code's snippet variables that make sense here; null for the rest (the default is used).</summary>
    private static string? Variable(string name, string? filePath, string? clipboard)
    {
        var fileName = filePath is null ? null : Path.GetFileName(filePath);
        return name switch
        {
            "TM_FILENAME" => fileName,
            // MainView.axaml.cs -> MainView: what a class in the file is called.
            "TM_FILENAME_BASE" => fileName?.Split('.')[0],
            "TM_FILEPATH" => filePath,
            "TM_DIRECTORY" => filePath is null ? null : Path.GetDirectoryName(filePath),
            "CURRENT_YEAR" => DateTime.Now.ToString("yyyy"),
            "CURRENT_MONTH" => DateTime.Now.ToString("MM"),
            "CURRENT_DATE" => DateTime.Now.ToString("dd"),
            "UUID" => Guid.NewGuid().ToString(),
            "CLIPBOARD" => clipboard,
            _ => null
        };
    }
}
