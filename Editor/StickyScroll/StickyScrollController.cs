using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AXamlIDE.Editor.Folding;
using AXamlIDE.Services.Navigation;
using AXamlIDE.Services.Settings;

namespace AXamlIDE.Editor.StickyScroll;

/// <summary>
/// Sticky scroll: the header lines of the blocks the top of the editor is inside (class, method, if... or AXAML
/// elements) stay pinned over the editor's first lines while you scroll through them, with their line numbers, so you
/// can see where you are. The blocks are the editor's folding regions; Core <see cref="StickyHeaders"/> picks which to
/// pin. Each pinned row is its line of the file, coloured by the same highlighter as hover cards, lined up with the
/// editor's text (scrolled sideways with it). Clicking one scrolls its line to the top and puts the caret there.
/// Settings > Navigation: on or off, and how many lines at most.
/// </summary>
public sealed class StickyScrollController : IDisposable
{
    private readonly EditorContext _ctx;
    private readonly FoldingController _folding;
    private readonly Border _host;
    private readonly StackPanel _rows;
    private IReadOnlyList<(int Line, string Text)> _shown = [];
    private List<StickyRange>? _ranges;   // the blocks by line, sorted; null = work them out again (folds or text changed)

    public StickyScrollController(EditorContext ctx, FoldingController folding, Border host, StackPanel rows)
    {
        _ctx = ctx;
        _folding = folding;
        _host = host;
        _rows = rows;

        var textView = ctx.Editor.TextArea.TextView;
        textView.ScrollOffsetChanged += (_, _) => Refresh();
        textView.VisualLinesChanged += (_, _) => Refresh();
        folding.Updated += () =>
        {
            _ranges = null;
            Refresh();
        };
        ctx.TextChanged += _ => _ranges = null;   // the folds' lines move with the text
        ctx.Attached += _ => Rebuild();
        // Both live as long as the app: unhooked in Dispose, or they'd keep the closed tab's whole editor.
        ctx.Highlighter.ThemeChanged += Rebuild;
        ctx.Settings.PropertyChanged += OnSettingsChanged;
    }

    /// <summary>The editor is closing: let go of the app-wide events.</summary>
    public void Dispose()
    {
        _ctx.Highlighter.ThemeChanged -= Rebuild;
        _ctx.Settings.PropertyChanged -= OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IEditorSettings.Features) or nameof(IEditorSettings.EditorFontFamily)
            or nameof(IEditorSettings.EditorFontSize) or nameof(IEditorSettings.ShowLineNumbers))
            Rebuild();
    }

    /// <summary>Lay the rows out again from scratch (theme, font or file changed).</summary>
    private void Rebuild()
    {
        _shown = [];
        _ranges = null;
        Refresh();
    }

    private void Refresh()
    {
        var editor = _ctx.Editor;
        var textView = editor.TextArea.TextView;
        var features = _ctx.Settings.Features;
        if (_ctx.Active is not { } active || !features.StickyScroll || !textView.VisualLinesValid || textView.VisualLines.Count == 0)
        {
            Hide();
            return;
        }

        var document = editor.Document;
        string LineText(int line) => document.GetText(document.GetLineByNumber(line));
        // Worked out once per change of the folds or the text, not on every scroll and redraw (it read every fold's
        // lines and header text: two thirds of what a caret move allocated in a 12,000-line file).
        _ranges ??= StickyHeaders.Sort(_folding.Foldings.Select(folding => new StickyRange(
            StickyHeaders.HeaderLine(LineText, document.GetLineByOffset(folding.StartOffset).LineNumber),
            document.GetLineByOffset(folding.EndOffset).LineNumber)));
        var topLine = textView.GetDocumentLineByVisualTop(textView.ScrollOffset.Y)?.LineNumber ?? 1;
        var lines = StickyHeaders.ComputeSorted(_ranges, topLine, Math.Clamp(features.StickyScrollMaxLines, 1, 10));
        if (lines.Count == 0)
        {
            Hide();
            return;
        }

        var wanted = lines.Select(line => (line, LineText(line))).ToList();
        if (!wanted.SequenceEqual(_shown))
        {
            // Rows still wanted (the class around both methods, say) are kept: each new one is coloured text.
            var kept = new Dictionary<(int, string), Control>();
            for (var index = 0; index < _shown.Count && index < _rows.Children.Count; index++)
                kept[_shown[index]] = _rows.Children[index];
            _shown = wanted;
            _rows.Children.Clear();
            foreach (var (line, text) in wanted)
                _rows.Children.Add(kept.TryGetValue((line, text), out var row) ? row : Row(line, text, active.LanguageId));
        }
        Position();
        _host.IsVisible = true;
    }

    private void Hide()
    {
        _host.IsVisible = false;
        if (_shown.Count > 0)
        {
            _shown = [];
            _rows.Children.Clear();
        }
    }

    /// <summary>One pinned line: its number in the gutter, then its text (the gutter width and sideways scroll set by <see cref="Position"/>).</summary>
    private Control Row(int line, string text, string language)
    {
        var editor = _ctx.Editor;
        var height = editor.TextArea.TextView.DefaultLineHeight;
        var code = ExpandTabs(text, editor.Options.IndentationSize);

        var number = new TextBlock
        {
            Text = line.ToString(System.Globalization.CultureInfo.InvariantCulture),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = editor.LineNumbersForeground,
            IsVisible = editor.ShowLineNumbers
        };
        var codeBlock = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap
        };
        if (_ctx.Highlighter.Highlight(language, code) is { } inlines)
            codeBlock.Inlines!.AddRange(inlines);
        else
            codeBlock.Text = code;

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Height = height,
            Background = Brushes.Transparent,   // the whole row takes the click
            Tag = line
        };
        // The editor's font, inherited by both text blocks.
        TextElement.SetFontFamily(row, editor.FontFamily);
        TextElement.SetFontSize(row, editor.FontSize);
        TextElement.SetFontWeight(row, editor.FontWeight);
        row.Children.Add(new Border { Child = number });
        var clip = new Border { ClipToBounds = true, Child = codeBlock };
        Grid.SetColumn(clip, 1);
        row.Children.Add(clip);
        row.PointerPressed += OnRowPressed;
        return row;
    }

    /// <summary>Line the rows up with the editor: the gutter as wide as its margins, the text scrolled sideways with it.</summary>
    private void Position()
    {
        var textArea = _ctx.Editor.TextArea;
        var textView = textArea.TextView;
        var gutter = textView.TranslatePoint(default, _host)?.X ?? 0;
        var numberMargin = textArea.LeftMargins.OfType<LineNumberMargin>().FirstOrDefault();
        var numberRight = numberMargin?.TranslatePoint(new Point(numberMargin.Bounds.Width, 0), _host)?.X ?? gutter;
        foreach (var row in _rows.Children.OfType<Grid>())
        {
            row.ColumnDefinitions[0].Width = new GridLength(Math.Max(0, gutter));
            if (row.Children[0] is Border { Child: TextBlock number })
                number.Margin = new Thickness(0, 0, Math.Max(0, gutter - numberRight), 0);
            if (row.Children[1] is Border { Child: TextBlock code })
                code.Margin = new Thickness(-textView.ScrollOffset.X, 0, 0, 0);
        }
    }

    /// <summary>A click on a pinned line: scroll it to the top (under the lines pinned above it) and put the caret on its text.</summary>
    private void OnRowPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { Tag: int line } row || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
            return;
        e.Handled = true;
        var editor = _ctx.Editor;
        var textView = editor.TextArea.TextView;
        var above = _rows.Children.IndexOf(row);
        var top = textView.GetVisualTopByDocumentLine(line) - above * textView.DefaultLineHeight;
        editor.ScrollToVerticalOffset(Math.Max(0, top));

        var documentLine = editor.Document.GetLineByNumber(line);
        var text = editor.Document.GetText(documentLine);
        editor.TextArea.Caret.Offset = documentLine.Offset + (text.Length - text.TrimStart().Length);
        editor.TextArea.Focus();
    }

    private static string ExpandTabs(string text, int tabSize)
    {
        if (!text.Contains('\t'))
            return text;
        var expanded = new StringBuilder();
        foreach (var c in text)
        {
            if (c == '\t')
                expanded.Append(' ', tabSize - expanded.Length % Math.Max(1, tabSize));
            else
                expanded.Append(c);
        }
        return expanded.ToString();
    }
}
