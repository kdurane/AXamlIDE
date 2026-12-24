using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using AXamlIDE.Editor.Hover;
using AXamlIDE.Models;
using AXamlIDE.Services.Editor;
using AXamlIDE.Services.Languages;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Editor.CodeActions;

/// <summary>
/// Quick actions (lightbulb margin, Ctrl+., the hover card's Quick Fix... link).
/// Inserts its margin at index 1, so construct it after the breakpoint margin (index 0) is added.
/// </summary>
public sealed class CodeActionController
{
    private readonly EditorContext _ctx;
    private readonly WorkspaceEditService _edits;
    private readonly XamlQuickFixService _xamlFixes;
    private readonly CodeActionMargin _margin;

    /// <summary>Raised just before the flyout opens (HoverController hides its tooltip).</summary>
    public event Action? FlyoutOpening;

    public CodeActionController(EditorContext ctx, WorkspaceEditService edits, XamlQuickFixService xamlFixes)
    {
        _ctx = ctx;
        _edits = edits;
        _xamlFixes = xamlFixes;

        // AXAML has no language server: the lightbulb shows where our own checks have something to offer.
        _margin = new CodeActionMargin(
            (line, anchor) => ShowCodeActionsAsync(line, fromLightbulb: true),
            () => IsAxaml(_ctx.Active) || _ctx.Languages.ClientFor(_ctx.Active)?.SupportsCodeActions == true,
            segment => !IsAxaml(_ctx.Active) || XamlQuickFixService.IsLintDiagnostic(segment));
        _ctx.Editor.TextArea.LeftMargins.Insert(1, _margin);

        _ctx.Attached += doc => _margin.SetDocument(doc);
    }

    /// <summary>Called when the active document's diagnostics change, to redraw the lightbulbs.</summary>
    public void RefreshMargin(OpenDocument document) => _margin.SetDocument(document);

    /// <param name="fromLightbulb">The margin's lightbulb was clicked: the menu opens under it.</param>
    public async Task<bool> ShowCodeActionsAsync(int? requestedLine = null, string? diagnosticHeader = null, bool fromLightbulb = false)
    {
        var editor = _ctx.Editor;

        if (IsAxaml(_ctx.Active))
            return await ShowXamlFixesAsync(_ctx.Active!, requestedLine, fromLightbulb);

        if (_ctx.Active is not { } document
            || _ctx.Languages.ConnectionFor(document) is not { Client: var client, Sync: var sync })
        {
            _ctx.Status("Open a document with an active language server to request quick actions.");
            return false;
        }

        if (!client.SupportsCodeActions)
        {
            _ctx.Status("The active language server does not support quick actions.");
            return false;
        }

        try
        {
            sync.Flush();
            var startOffset = editor.SelectionLength > 0
                ? editor.SelectionStart
                : requestedLine is { } lineNumber
                    ? document.Document.GetLineByNumber(lineNumber).Offset
                    : document.Document.GetLineByOffset(editor.CaretOffset).Offset;
            var endOffset = editor.SelectionLength > 0
                ? editor.SelectionStart + editor.SelectionLength
                : requestedLine is { } requestedLineNumber
                    ? document.Document.GetLineByNumber(requestedLineNumber).EndOffset
                    : document.Document.GetLineByOffset(editor.CaretOffset).EndOffset;
            var start = document.Document.GetLocation(startOffset);
            var end = document.Document.GetLocation(endOffset);
            var range = new LspRange(start.Line - 1, start.Column - 1, end.Line - 1, end.Column - 1);
            var all = document.Diagnostics.Select(segment => ToLsp(document, segment)).ToArray();
            var diagnostics = all.Where(diagnostic => LspHelpers.RangesOverlap(range, RangeOf(diagnostic))).ToArray();
            var actions = await client.CodeActionsAsync(document.Uri, range, diagnostics);

            // Fixes first, then refactorings. An error with no fix still gets the
            // refactorings (Roslyn has no fix for many knock-on errors, e.g. CS9174 when the type itself is missing).
            var fixes = actions.Where(IsQuickFix).ToList();
            var refactorings = actions.Where(action => !IsQuickFix(action)).ToList();
            var hasError = diagnostics.Any(diagnostic => diagnostic.Severity == LspDiagnosticSeverity.Error);
            var usingsElsewhere = hasError && fixes.Count == 0
                ? await MissingUsingsElsewhereAsync(document, client, all.Except(diagnostics))
                : [];
            if (!ReferenceEquals(document, _ctx.Active))
                return false;
            if (actions.Count == 0 && usingsElsewhere.Count == 0)
            {
                _ctx.Status(diagnostics.Length > 0
                    ? "No quick fixes are available for this problem."
                    : "No quick actions are available at the caret or selection.");
                return false;
            }

            var header = diagnosticHeader ?? string.Join(
                Environment.NewLine,
                diagnostics.Select(diagnostic => diagnostic.Message).Distinct(StringComparer.Ordinal));
            FlyoutOpening?.Invoke();
            ShowCodeActionFlyout(new CodeActionMenu(fixes, refactorings, usingsElsewhere, NoFixHere: hasError && fixes.Count == 0),
                client, header, startOffset, fromLightbulb);
            return true;
        }
        catch (Exception ex)
        {
            _ctx.Status($"Quick action failed: {ex.Message}");
            return false;
        }
    }

    private static bool IsAxaml(OpenDocument? document) => document?.LanguageId == LanguageIds.Axaml;

    /// <summary>The AXAML checks' fixes for the caret's line, the selection, or the lightbulb's line (XamlQuickFixService).</summary>
    private async Task<bool> ShowXamlFixesAsync(OpenDocument document, int? requestedLine, bool fromLightbulb)
    {
        var editor = _ctx.Editor;
        var text = document.Document;
        int start, end;
        if (editor.SelectionLength > 0)
            (start, end) = (editor.SelectionStart, editor.SelectionStart + editor.SelectionLength);
        else
        {
            var line = requestedLine is { } number ? text.GetLineByNumber(number) : text.GetLineByOffset(editor.CaretOffset);
            (start, end) = (line.Offset, line.EndOffset);
        }

        var (fixes, messages) = await _xamlFixes.GetAsync(document, start, end);
        if (!ReferenceEquals(document, _ctx.Active))
            return false;
        if (fixes.Count == 0)
        {
            _ctx.Status(messages.Count > 0 ? "No quick fixes are available for this problem." : "No quick actions are available at the caret or selection.");
            return false;
        }

        var flyout = new MenuFlyout();
        if (messages.Count > 0)
        {
            flyout.Items.Add(new MenuItem
            {
                IsEnabled = false,
                Header = new TextBlock
                {
                    Text = string.Join(Environment.NewLine, messages),
                    Foreground = HoverCard.DiagnosticBrush(LspDiagnosticSeverity.Warning),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 360
                }
            });
            flyout.Items.Add(new Separator());
        }
        var version = text.Version;
        foreach (var fix in fixes)
        {
            var item = NewItem(fix.Title, withIcon: true);
            item.Click += (_, _) => ApplyXamlFix(document, fix, version);
            flyout.Items.Add(item);
        }
        FlyoutOpening?.Invoke();
        ShowFlyoutAt(flyout, start, fromLightbulb);
        return true;
    }

    /// <summary>Applies the fix's edits as one undo step, if the text hasn't changed since it was worked out.</summary>
    private void ApplyXamlFix(OpenDocument document, XamlQuickFix fix, ITextSourceVersion? version)
    {
        var text = document.Document;
        if (version is not null && text.Version is { } now && !version.Equals(now))
        {
            _ctx.Status("The file changed: press Ctrl+. again for its quick fixes.");
            return;
        }
        text.BeginUpdate();
        try
        {
            foreach (var edit in fix.Edits.OrderByDescending(e => e.Start))
                text.Replace(edit.Start, edit.End - edit.Start, edit.NewText);
        }
        finally
        {
            text.EndUpdate();
        }
        _ctx.Status($"Applied '{fix.Title}'.");
    }

    internal static bool IsQuickFix(LspCodeAction action)
        => action.Kind is { } kind && (kind == "quickfix" || kind.StartsWith("quickfix.", StringComparison.Ordinal));

    internal static LspDiagnostic ToLsp(OpenDocument document, Models.DiagnosticSegment segment)
    {
        var start = document.Document.GetLocation(segment.StartOffset);
        var end = document.Document.GetLocation(segment.EndOffset);
        return new LspDiagnostic(start.Line - 1, start.Column - 1, end.Line - 1, end.Column - 1,
            segment.Severity, segment.Message, segment.RawDiagnostic);
    }

    internal static LspRange RangeOf(LspDiagnostic diagnostic)
        => new(diagnostic.StartLine, diagnostic.StartChar, diagnostic.EndLine, diagnostic.EndChar);

    /// <summary>At most this many other errors are asked about for a missing using (one request each).</summary>
    private const int MaxErrorsElsewhere = 10;

    /// <summary>
    /// The error here has no fix: it's often a knock-on of a missing using elsewhere in the file (a type that can't be
    /// found makes errors wherever it's used). The add-using fixes of the file's other errors, offered here together
    /// ("Import missing references in file"), each with the line it's for.
    /// </summary>
    private static async Task<IReadOnlyList<(LspCodeAction Action, int Line)>> MissingUsingsElsewhereAsync(
        OpenDocument document, LspClient client, IEnumerable<LspDiagnostic> others)
    {
        var errors = others
            .Where(diagnostic => diagnostic.Severity == LspDiagnosticSeverity.Error)
            .DistinctBy(diagnostic => (diagnostic.StartLine, diagnostic.StartChar))
            .Take(MaxErrorsElsewhere)
            .ToList();
        var results = await Task.WhenAll(errors.Select(async error =>
        {
            try
            {
                var actions = await client.CodeActionsAsync(document.Uri, RangeOf(error), [error]);
                return actions.Where(action => IsQuickFix(action) && IsAddUsing(action)).Select(action => (action, error.StartLine + 1));
            }
            catch (Exception)
            {
                return [];   // one error's fixes failing shouldn't lose the others
            }
        }));
        return [.. results.SelectMany(found => found).DistinctBy(found => found.action.Title, StringComparer.Ordinal)];
    }

    /// <summary>Roslyn's add-using fix is titled with the directive itself: "using System.Collections.ObjectModel;".</summary>
    internal static bool IsAddUsing(LspCodeAction action)
        => action.Title.StartsWith("using ", StringComparison.Ordinal) && action.Title.EndsWith(';');

    /// <summary>What the quick-actions menu lists, in its sections.</summary>
    private sealed record CodeActionMenu(
        IReadOnlyList<LspCodeAction> Fixes,
        IReadOnlyList<LspCodeAction> Refactorings,
        IReadOnlyList<(LspCodeAction Action, int Line)> UsingsElsewhere,
        bool NoFixHere);

    /// <summary>
    /// The quick-actions list: the diagnostics it's for (in their colour), then the fixes, any missing usings from
    /// elsewhere in the file (when the problem here has no fix), then the refactorings. A MenuFlyout, so it's light
    /// dismissable and keyboard-driven (it takes focus on purpose: it was asked for).
    /// </summary>
    private void ShowCodeActionFlyout(CodeActionMenu menu, LspClient client, string? diagnosticHeader, int offset, bool fromLightbulb)
    {
        var flyout = new MenuFlyout();
        if (!string.IsNullOrWhiteSpace(diagnosticHeader))
        {
            flyout.Items.Add(new MenuItem
            {
                IsEnabled = false,
                Header = new TextBlock
                {
                    Text = diagnosticHeader,
                    Foreground = HoverCard.DiagnosticBrush(LspDiagnosticSeverity.Error),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 360
                }
            });
            flyout.Items.Add(new Separator());
        }

        foreach (var action in menu.Fixes)
            flyout.Items.Add(CreateActionItem(action, client));
        if (menu.NoFixHere)
            flyout.Items.Add(new MenuItem
            {
                IsEnabled = false,
                Header = menu.UsingsElsewhere.Count > 0
                    ? "No fix for this problem here; it may come from a missing using:"
                    : "No fix for this problem"
            });
        foreach (var (action, usingLine) in menu.UsingsElsewhere)
        {
            var item = CreateActionItem(action, client);
            item.Header = new TextBlock { Text = $"{action.Title}   (line {usingLine})", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
            flyout.Items.Add(item);
        }
        if (menu.Refactorings.Count > 0 && flyout.Items.Count > 0 && flyout.Items[^1] is not Separator)
            flyout.Items.Add(new Separator());
        foreach (var action in menu.Refactorings)
            flyout.Items.Add(CreateActionItem(action, client));

        ShowFlyoutAt(flyout, offset, fromLightbulb);
    }

    /// <summary>
    /// Opens the menu under the first row of the offset's line: below the lightbulb when that was clicked, else below
    /// the line's first character. Anchored to that row, so where there's no room below it opens above the row.
    /// </summary>
    private void ShowFlyoutAt(MenuFlyout flyout, int offset, bool fromLightbulb)
    {
        var editor = _ctx.Editor;
        var view = editor.TextArea.TextView;
        var document = editor.Document;
        var line = document.GetLineByOffset(offset);
        var visualLine = view.GetOrConstructVisualLine(line);
        var firstRow = visualLine.TextLines[0];
        var top = visualLine.GetTextLineVisualYPosition(firstRow, VisualYPosition.LineTop) - view.VerticalOffset;
        var bottom = visualLine.GetTextLineVisualYPosition(firstRow, VisualYPosition.LineBottom) - view.VerticalOffset;

        double left, width;
        if (fromLightbulb && _margin.TranslatePoint(default, view) is { } marginTopLeft)
            (left, width) = (marginTopLeft.X, _margin.Bounds.Width);
        else
        {
            var textStart = line.Offset + TextUtilities.GetLeadingWhitespace(document, line).Length;
            left = view.GetVisualPosition(new TextViewPosition(document.GetLocation(textStart)), VisualYPosition.LineTop).X
                   - view.HorizontalOffset;
            width = 1;
        }
        var row = view.TranslatePoint(new Point(left, top), editor) is { } rowTopLeft
            ? new Rect(rowTopLeft, new Size(width, bottom - top))
            : new Rect(0, 0, width, bottom - top);

        // The positioner is handed the editor's own rectangle: the row is moved to where it sits inside that.
        flyout.Placement = PlacementMode.Custom;
        flyout.CustomPopupPlacementCallback = placement =>
        {
            placement.AnchorRectangle = new Rect(placement.AnchorRectangle.TopLeft + row.TopLeft, row.Size);
            placement.Anchor = PopupAnchor.BottomLeft;
            placement.Gravity = PopupGravity.BottomRight;
            placement.Offset = default;
            placement.ConstraintAdjustment |= PopupPositionerConstraintAdjustment.FlipY
                                              | PopupPositionerConstraintAdjustment.SlideX
                                              | PopupPositionerConstraintAdjustment.SlideY;
        };
        flyout.ShowAt(editor);
    }

    /// <summary>
    /// One quick action. Roslyn's groups ("Suppress or configure issues") and fix-alls become submenus:
    /// the client is meant to offer their choices, not send them back to the server.
    /// </summary>
    private MenuItem CreateActionItem(LspCodeAction action, LspClient client)
    {
        var item = NewItem(action.Title, withIcon: true);
        var nested = RoslynCodeActions.Nested(action);
        var fixAllData = RoslynCodeActions.CommandName(action) == RoslynCodeActions.FixAllCommand
            ? RoslynCodeActions.CommandData(action)
            : null;

        if (nested.Count > 0)
            AddNestedItems(item.Items, action.Title, nested, client);
        else if (fixAllData is { } data && RoslynCodeActions.FixAllFlavors(data).Count > 0)
            AddFixAllItems(item.Items, data, action.Title, client);
        else
            item.Click += async (_, _) => await ApplyCodeActionAsync(action, client);
        return item;
    }

    /// <summary>
    /// A group's actions, as submenus following each one's path: "Suppress CA1822" &gt; "in Source",
    /// "Configure CA1822 severity" &gt; "Warning".
    /// </summary>
    private void AddNestedItems(ItemCollection items, string groupTitle, IReadOnlyList<LspCodeAction> nested, LspClient client)
    {
        foreach (var action in nested)
        {
            var path = RoslynCodeActions.MenuPath(action, groupTitle);
            var owner = items;
            foreach (var segment in path.SkipLast(1))
            {
                var submenu = owner.OfType<MenuItem>().FirstOrDefault(i => Equals(i.Tag, segment));
                if (submenu is null)
                {
                    submenu = NewItem(segment, withIcon: false);
                    owner.Add(submenu);
                }
                owner = submenu.Items;
            }

            var data = RoslynCodeActions.CommandData(action) ?? RoslynCodeActions.Data(action);
            if (data is { } fixAll && RoslynCodeActions.FixAllFlavors(fixAll).Count > 0)
            {
                // Its path ends like the single fix's ("in Source"): its title says it's the fix-all ("Fix All: in Source")
                var fixAllItem = NewItem(action.Title, withIcon: false);
                AddFixAllItems(fixAllItem.Items, fixAll, action.Title, client);
                owner.Add(fixAllItem);
            }
            else
            {
                var leaf = NewItem(path[^1], withIcon: false);
                leaf.Click += async (_, _) => await ApplyCodeActionAsync(action, client);
                owner.Add(leaf);
            }
        }
    }

    /// <summary>"Document", "Project", "Solution": one item per scope the fix-all offers.</summary>
    private void AddFixAllItems(ItemCollection items, JsonElement data, string title, LspClient client)
    {
        foreach (var scope in RoslynCodeActions.FixAllFlavors(data))
        {
            var item = NewItem(ScopeLabel(scope), withIcon: false);
            item.Click += async (_, _) => await ApplyFixAllAsync(data, scope, title, client);
            items.Add(item);
        }
    }

    /// <summary>"ContainingMember" → "Containing member".</summary>
    private static string ScopeLabel(string scope)
    {
        var label = new System.Text.StringBuilder();
        foreach (var c in scope)
        {
            if (char.IsUpper(c) && label.Length > 0)
                label.Append(' ').Append(char.ToLowerInvariant(c));
            else
                label.Append(c);
        }
        return label.ToString();
    }

    private static MenuItem NewItem(string text, bool withIcon) => new()
    {
        Tag = text,
        Header = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 },
        Icon = withIcon
            ? new PathIcon
            {
                Data = LightbulbIcon,
                Width = 14,
                Height = 14,
                Foreground = HoverCard.DiagnosticBrush(LspDiagnosticSeverity.Warning)
            }
            : null
    };

    private async Task ApplyFixAllAsync(JsonElement data, string scope, string title, LspClient client)
    {
        try
        {
            _ctx.Status($"Applying '{title}' ({scope})…");
            var response = await client.ResolveFixAllAsync(data, scope);
            var applied = response.TryGetProperty("edit", out var edit) && _edits.Apply(edit);
            _ctx.Status(applied
                ? $"Applied '{title}' ({scope}). Review and save modified documents."
                : $"'{title}' ({scope}) had nothing to change.");
        }
        catch (Exception ex)
        {
            _ctx.Status($"Quick action failed: {ex.Message}");
        }
    }

    private static readonly Geometry LightbulbIcon = Geometry.Parse(
        "M12 2a7 7 0 0 0-4 12.75V17a2 2 0 0 0 2 2h4a2 2 0 0 0 2-2v-2.25A7 7 0 0 0 12 2m2 13.5V17h-4v-1.5l-.8-.55a5 5 0 1 1 5.6 0zM10 21h4v1h-4z");

    private async Task ApplyCodeActionAsync(LspCodeAction action, LspClient client)
    {
        try
        {
            var selected = client.SupportsCodeActionResolve
                ? await client.ResolveCodeActionAsync(action)
                : action;
            var didWork = false;
            if (selected.Edit is { } edit && _edits.Apply(edit))
                didWork = true;

            if (selected.Command is { } command)
            {
                if (command.ValueKind != JsonValueKind.Object
                    || !command.TryGetProperty("command", out var commandName)
                    || commandName.GetString() is not { Length: > 0 } name)
                    throw new InvalidOperationException($"Quick action '{selected.Title}' returned an invalid command.");

                var arguments = command.TryGetProperty("arguments", out var values)
                    ? values.Clone()
                    : (JsonElement?)null;

                if (name == RoslynCodeActions.NestedCommand)
                {
                    // Only known once resolved: offer the group's choices where the caret is
                    var flyout = new MenuFlyout();
                    AddNestedItems(flyout.Items, selected.Title, RoslynCodeActions.Nested(selected), client);
                    if (flyout.Items.Count > 0)
                        ShowFlyoutAt(flyout, _ctx.Editor.CaretOffset, fromLightbulb: false);
                    return;
                }
                if (name == RoslynCodeActions.FixAllCommand)
                {
                    if (arguments is not { ValueKind: JsonValueKind.Array } args
                        || args.GetArrayLength() == 0)
                    {
                        throw new InvalidOperationException(
                            "Roslyn Fix All did not provide its arguments.");
                    }
                    var response = await client.ResolveFixAllAsync(args[0], "Document");

                    if (response.TryGetProperty("edit", out var fixAllEdit) && _edits.Apply(fixAllEdit))
                        didWork = true;
                }
                else
                {
                    await client.ExecuteCommandAsync(name, arguments);
                    didWork = true;
                }
            }

            _ctx.Status(didWork
                ? $"Applied '{selected.Title}'. Review and save modified documents."
                : $"'{selected.Title}' did not contain an applicable edit or command.");
        }
        catch (Exception ex)
        {
            _ctx.Status($"Quick action failed: {ex.Message}");
        }
    }
}
