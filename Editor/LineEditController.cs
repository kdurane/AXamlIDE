using System;
using AvaloniaEdit.Editing;
using AXamlIDE.Services.Typing;

namespace AXamlIDE.Editor;

/// <summary>
/// Edit > Line: move lines up/down, duplicate, delete, join, upper/lower case. Core <see cref="LineEdits"/> works
/// out the change; this applies it as one undo step and puts the selection back where it says, keeping its direction.
/// Works on the main caret (the pane drops extra carets first).
/// </summary>
public sealed class LineEditController(EditorContext ctx)
{
    public void Run(Func<string, int, int, LineEdit?> edit)
    {
        if (ctx.Active is null || ctx.Editor.IsReadOnly)
            return;

        var area = ctx.Editor.TextArea;
        var caret = area.Caret.Offset;
        var anchor = caret;
        if (!area.Selection.IsEmpty)
        {
            var segment = area.Selection.SurroundingSegment;
            anchor = caret == segment.Offset ? segment.EndOffset : segment.Offset;
        }

        var document = ctx.Editor.Document;
        if (edit(document.Text, anchor, caret) is not { } change)
            return;

        using (document.RunUpdate())   // one undo step
            document.Replace(change.Offset, change.Length, change.Text);

        area.Caret.Offset = change.Caret;
        area.Selection = change.Anchor == change.Caret
            ? Selection.Create(area, change.Caret, change.Caret)
            : Selection.Create(area, change.Anchor, change.Caret);
        area.Caret.BringCaretToView();
    }
}
