using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Editor.Navigation;

/// <summary>
/// Expand Selection / Shrink Selection (VS's Shift+Alt+= / Shift+Alt+-, VS Code's Shift+Alt+Right / Left, Rider's
/// Ctrl+W): each Expand grows the selection to the next piece of C# around it (word, argument, expression, statement,
/// block, member, type), as Roslyn's selection ranges give them. Shrink steps back through the selections Expand
/// made, as long as nothing else moved the selection since.
/// </summary>
public sealed class SelectionRangeController(EditorContext ctx)
{
    // (before, after) of each Expand, latest last.
    private readonly Stack<((int Start, int Length) Before, (int Start, int Length) After)> _steps = new();

    public async Task ExpandAsync()
    {
        if (ctx.Active is not { } document || ctx.Languages.ConnectionFor(document) is not { } connection
            || !connection.Client.SupportsSelectionRange)
        {
            ctx.Status("Expand Selection works in C# files, once the language server has loaded.");
            return;
        }

        var editor = ctx.Editor;
        var before = (editor.SelectionStart, editor.SelectionLength);
        if (_steps.Count > 0 && _steps.Peek().After != before)
            _steps.Clear();   // the selection moved since the last Expand

        try
        {
            connection.Sync.Flush();
            var at = document.Document.GetLocation(before.SelectionStart);
            var ranges = await connection.Client.SelectionRangesAsync(document.Uri, at.Line - 1, at.Column - 1);
            if (!ReferenceEquals(ctx.Active, document) || (editor.SelectionStart, editor.SelectionLength) != before)
                return;   // moved on while asking

            var end = before.SelectionStart + before.SelectionLength;
            foreach (var range in ranges)
            {
                var start = document.OffsetOf(range.StartLine, range.StartChar);
                var rangeEnd = document.OffsetOf(range.EndLine, range.EndChar);
                if (start > before.SelectionStart || rangeEnd < end || rangeEnd - start <= before.SelectionLength)
                    continue;   // doesn't take in the selection, or no bigger
                editor.Select(start, rangeEnd - start);
                _steps.Push((before, (start, rangeEnd - start)));
                return;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ctx.Status($"Expand Selection failed: {ex.Message}");
        }
    }

    public void Shrink()
    {
        var current = (ctx.Editor.SelectionStart, ctx.Editor.SelectionLength);
        if (_steps.Count == 0 || _steps.Peek().After != current)
        {
            _steps.Clear();
            return;
        }
        var (start, length) = _steps.Pop().Before;
        if (length == 0)
        {
            ctx.Editor.Select(start, 0);
            ctx.Editor.CaretOffset = start;
        }
        else
            ctx.Editor.Select(start, length);
    }
}
