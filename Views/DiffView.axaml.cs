using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.TextMate;
using AXamlIDE.Editor;
using AXamlIDE.Editor.Diff;
using AXamlIDE.Editor.Highlighting;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Editor;
using AXamlIDE.Services.Git;
using AXamlIDE.Services.Settings;
using AXamlIDE.ViewModels;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.Views;

/// <summary>
/// A diff tab (DataContext: <see cref="DiffDockable"/>): the two versions side by side, with syntax colours, each
/// side's own line numbers, coloured added/removed lines, and scrolling kept together. Each side's text is that
/// version as it is: the lines one side doesn't have are space on the other (Editor/Diff/DiffSpacing), not blank
/// lines, so copying gives the real text, and the right side of the unstaged changes is the file itself, editable
/// (DiffDockable.RightDocument), as in Visual Studio and VS Code.
/// While its tab is the active one it takes the Edit menu's actions an editor would (Find, Copy, Select All,
/// next/previous change, and Undo, Cut, Paste... on the editable side), on the side last clicked into: each side
/// has its own find panel, as in Visual Studio.
/// Made by Views/DockViewCache; <see cref="Shutdown"/> when the tab is closed.
/// </summary>
public partial class DiffView : UserControl, IRecipient<EditorActionMessage>
{
    private readonly DiffDockable _diff = null!;
    private readonly IEditorSettings _settings = null!;
    private readonly EditorGrammars _grammars = null!;
    private readonly Side _left = null!;
    private readonly Side _right = null!;
    private readonly IMessenger _messenger = null!;
    private readonly TextDocument _leftDocument = new();
    private readonly TextDocument _binaryDocument = new("Binary file: not shown.");
    private TextEditor _focused = null!;   // the side Find and Copy act on: the last one clicked into (right at first)
    private bool _syncingScroll;

    /// <summary>For the XAML designer only.</summary>
    public DiffView()
    {
        InitializeComponent();
    }

    public DiffView(DiffDockable diff, EditorServices services) : this()
    {
        _diff = diff;
        _settings = services.Settings;
        _grammars = services.Grammars;
        _messenger = services.Messenger;
        DataContext = diff;
        _focused = RightEditor;
        LeftEditor.TextArea.GotFocus += (_, _) => _focused = LeftEditor;
        RightEditor.TextArea.GotFocus += (_, _) => _focused = RightEditor;

        _left = new Side(LeftEditor, isLeft: true, _grammars, diff.FilePath);
        _right = new Side(RightEditor, isLeft: false, _grammars, diff.FilePath);
        LeftEditor.Document = _leftDocument;
        ApplySettings();
        OverviewRuler.Attach(RightEditor);

        LeftEditor.TextArea.TextView.ScrollOffsetChanged += (_, _) => FollowScroll(LeftEditor, RightEditor);
        RightEditor.TextArea.TextView.ScrollOffsetChanged += (_, _) => FollowScroll(RightEditor, LeftEditor);
        diff.PropertyChanged += OnDiffPropertyChanged;
        _settings.PropertyChanged += OnSettingsChanged;
        _messenger.Register(this);
        Show();
    }

    public void Shutdown()
    {
        _messenger.Unregister<EditorActionMessage>(this);
        _diff.PropertyChanged -= OnDiffPropertyChanged;
        _settings.PropertyChanged -= OnSettingsChanged;
        RightEditor.Document = new TextDocument();   // let go of the file's document (its own tab may stay open)
        _left.Dispose();
        _right.Dispose();
    }

    private void OnDiffPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DiffDockable.Diff) or nameof(DiffDockable.RightDocument) or nameof(DiffDockable.CanEditRight))
            Show();
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        ApplySettings();
        Show();   // spaces are whole lines: a new font size changes them
    }

    private void ApplySettings()
    {
        var theme = _grammars.LoadTheme(_settings.SelectedTheme);
        foreach (var side in new[] { _left, _right })
        {
            side.Editor.FontFamily = new FontFamily(EditorSettings.ResolveFontFamily(_settings.EditorFontFamily, _settings.FontLigatures));
            side.Editor.FontSize = _settings.EditorFontSize;
            side.TextMate.SetTheme(theme);
        }
    }

    /// <summary>
    /// Show the latest: each side's text, and the diff laid over it. The texts are only set when they changed, so
    /// the caret and scroll position stay (it's shown again on every save, and while typing on the right).
    /// </summary>
    private void Show()
    {
        var binary = _diff.Diff is { IsBinary: true };
        SetText(_leftDocument, _diff.LeftText);
        var leftDocument = binary ? _binaryDocument : _leftDocument;
        var rightDocument = binary ? _binaryDocument : _diff.RightDocument;
        if (!ReferenceEquals(LeftEditor.Document, leftDocument))
            LeftEditor.Document = leftDocument;
        if (!ReferenceEquals(RightEditor.Document, rightDocument))
            RightEditor.Document = rightDocument;
        LeftEditor.IsReadOnly = true;
        RightEditor.IsReadOnly = binary || !_diff.CanEditRight;

        if (_diff.Diff is not { IsBinary: false } diff)
        {
            _left.Show(DiffSideLayout.Plain(leftDocument.LineCount));
            _right.Show(DiffSideLayout.Plain(rightDocument.LineCount));
            OverviewRuler.Diff = null;
            return;
        }
        var left = DiffSideLayout.Build(diff.Left, leftDocument.LineCount, leftDocument.TextLength == 0);
        var right = DiffSideLayout.Build(diff.Right, rightDocument.LineCount, rightDocument.TextLength == 0);
        var rows = Math.Max(left.RowCount, right.RowCount);
        _left.Show(left.PaddedTo(rows));
        _right.Show(right.PaddedTo(rows));
        OverviewRuler.Diff = diff;
    }

    /// <summary>The old version's text (read-only, ours): replaced only when git gave another, with no undo.</summary>
    private static void SetText(TextDocument document, string text)
    {
        if (document.Text == text)
            return;
        document.Text = text;
        document.UndoStack.ClearAll();
    }

    // Both sides are the same height (lines plus spaces, DiffSideLayout), so the same offset shows the same place.
    // The offset is read from the text view, not the editor: when the text view scrolls itself (to a find match, or
    // the caret) it raises ScrollOffsetChanged before telling its ScrollViewer, whose offset (what
    // TextEditor.VerticalOffset reads) is still the old one here.
    private void FollowScroll(TextEditor from, TextEditor to)
    {
        if (_syncingScroll)
            return;
        _syncingScroll = true;
        var offset = from.TextArea.TextView.ScrollOffset;
        to.ScrollToOffset(offset.X, offset.Y);
        _syncingScroll = false;
    }

    private void OnPreviousChangeClick(object? sender, RoutedEventArgs e) => GoToChange(forward: false);

    private void OnNextChangeClick(object? sender, RoutedEventArgs e) => GoToChange(forward: true);

    /// <summary>
    /// The next (or previous) block of changes, by row: each side's caret goes to the block's first line, or the
    /// line after the space where that side has none, and the side that has the lines is scrolled to them.
    /// </summary>
    private void GoToChange(bool forward)
    {
        var focused = ReferenceEquals(_focused, LeftEditor) ? _left : _right;
        if (_diff.NextChange(focused.Layout.RowOf(_focused.TextArea.Caret.Line), forward) is not { } row)
            return;
        foreach (var side in new[] { _left, _right })
        {
            side.Editor.TextArea.Caret.Line = side.Layout.LineAtRow(row);
            side.Editor.TextArea.Caret.Column = 1;
        }
        var shown = _left.Layout.RowOf(_left.Layout.LineAtRow(row)) == row ? _left : _right;
        shown.Editor.ScrollToLine(shown.Layout.LineAtRow(row));
    }

    private bool RightIsFocusedAndEditable => ReferenceEquals(_focused, RightEditor) && !RightEditor.IsReadOnly;

    /// <summary>An editor action from a menu or key binding (see EditorCommands), while this is the tab in use.</summary>
    public void Receive(EditorActionMessage message)
    {
        if (!_diff.IsCurrent)
            return;
        switch (message.Action)
        {
            case EditorAction.Find: OpenSearchPanel(replace: false); break;
            case EditorAction.Replace: OpenSearchPanel(replace: true); break;
            case EditorAction.Copy: _focused.Copy(); break;
            case EditorAction.SelectAll: _focused.SelectAll(); break;
            case EditorAction.NextChange: GoToChange(forward: true); break;
            case EditorAction.PreviousChange: GoToChange(forward: false); break;
            case EditorAction.Undo when RightIsFocusedAndEditable: RightEditor.Undo(); break;
            case EditorAction.Redo when RightIsFocusedAndEditable: RightEditor.Redo(); break;
            case EditorAction.Cut when RightIsFocusedAndEditable: RightEditor.Cut(); break;
            case EditorAction.Paste when RightIsFocusedAndEditable: RightEditor.Paste(); break;
        }
    }

    /// <summary>Ctrl+F / Ctrl+H: the focused side's find panel (Replace only on the editable side), searching for its selected text when there is some.</summary>
    private void OpenSearchPanel(bool replace)
    {
        if (_focused.SearchPanel is not { } panel)
            return;
        if (_focused.SelectionLength > 0 && !_focused.SelectedText.Contains('\n'))
            panel.SearchPattern = _focused.SelectedText;
        panel.IsReplaceMode = replace && !_focused.IsReadOnly;
        panel.Open();
        Dispatcher.UIThread.Post(panel.Reactivate, DispatcherPriority.Input);
    }

    // ------------------------------------------------------------- right-click menu (SideMenu)

    /// <summary>The menu acts on the side it opened on; Copy and Cut only with something selected, Cut and Paste only where it can be edited.</summary>
    private void OnContextMenuOpening(object? sender, EventArgs e)
    {
        if (sender is FlyoutBase { Target: TextEditor editor })
            _focused = editor;
        var selected = _focused.SelectionLength > 0;
        var editable = !_focused.IsReadOnly;
        CopyMenuItem.IsEnabled = selected;
        CutMenuItem.IsVisible = PasteMenuItem.IsVisible = editable;
        CutMenuItem.IsEnabled = selected;
    }

    private void OnCutClick(object? sender, RoutedEventArgs e) => ApplicationCommands.Cut.Execute(null, _focused.TextArea);

    private void OnCopyClick(object? sender, RoutedEventArgs e) => ApplicationCommands.Copy.Execute(null, _focused.TextArea);

    private void OnPasteClick(object? sender, RoutedEventArgs e) => ApplicationCommands.Paste.Execute(null, _focused.TextArea);

    private void OnFindClick(object? sender, RoutedEventArgs e) => OpenSearchPanel(replace: false);

    private void OnSelectAllClick(object? sender, RoutedEventArgs e) => ApplicationCommands.SelectAll.Execute(null, _focused.TextArea);

    /// <summary>
    /// One side: its editor, TextMate colouring, line backgrounds, line numbers and the spaces opposite the other
    /// side's lines, with our own caret and selection (AvaloniaEdit's would cover the spaces too: LineBands).
    /// </summary>
    private sealed class Side : IDisposable
    {
        private readonly DiffLineRenderer _renderer;
        private readonly DiffLineNumberMargin _numbers = new();
        private readonly DiffSpacerGenerator _spacers = new();
        private readonly SelectionRenderer _selection;
        private List<DocumentLine> _primed = [];   // lines built with a space (so the text view knows their height)
        private bool _primeQueued;
        private bool _primeWaiting;   // the text view hasn't been laid out yet: prime once it has

        public Side(TextEditor editor, bool isLeft, EditorGrammars grammars, string filePath)
        {
            Editor = editor;
            var textView = editor.TextArea.TextView;
            _renderer = new DiffLineRenderer(isLeft);
            textView.BackgroundRenderers.Add(_renderer);
            textView.ElementGenerators.Add(_spacers);
            editor.TextArea.LeftMargins.Insert(0, _numbers);
            textView.AddHandler(InputElement.PointerPressedEvent, OnRightPressed, RoutingStrategies.Tunnel);

            _selection = new SelectionRenderer(editor.TextArea);
            textView.BackgroundRenderers.Add(_selection);
            editor.TextArea.SelectionBrush = Brushes.Transparent;   // AvaloniaEdit's own selection layer draws nothing
            textView.BackgroundRenderers.Add(new CaretRenderer(editor.TextArea));
            editor.TextArea.Caret.CaretBrush = Brushes.Transparent;

            textView.DocumentChanged += (_, _) => _primed = [];   // those lines were another document's
            textView.VisualLinesChanged += (_, _) =>
            {
                if (_primeWaiting)
                    QueuePrime();
            };

            TextMate = editor.InstallTextMate(grammars);
            TextMate.AppliedTheme += (_, installation) =>
            {
                TextMateController.ApplyBrushAction(installation, "editor.background", brush => editor.Background = brush);
                TextMateController.ApplyBrushAction(installation, "editor.foreground", brush => editor.Foreground = brush);
                if (!TextMateController.ApplyBrushAction(installation, "editorLineNumber.foreground", brush => _numbers.Foreground = brush))
                    _numbers.Foreground = editor.Foreground;
                if (!TextMateController.ApplyBrushAction(installation, "editor.selectionBackground", brush => _selection.Brush = brush)
                    && Avalonia.Application.Current!.TryGetResource("TextAreaSelectionBrush", null, out var resource) && resource is IBrush fallback)
                    _selection.Brush = fallback;
            };
            if (grammars.ScopeForFile(filePath) is { } scope)
                TextMate.SetGrammar(scope);
        }

        public TextEditor Editor { get; }
        public TextMate.Installation TextMate { get; }
        public DiffSideLayout Layout { get; private set; } = DiffSideLayout.Plain(1);

        public void Show(DiffSideLayout layout)
        {
            Layout = layout;
            _renderer.Layout = layout;
            _numbers.Layout = layout;
            _spacers.Layout = layout;
            Editor.TextArea.TextView.Redraw();
            QueuePrime();
        }

        private void QueuePrime()
        {
            if (_primeQueued)
                return;
            _primeQueued = true;
            Dispatcher.UIThread.Post(Prime, DispatcherPriority.Background);   // after the layout the redraw asked for
        }

        /// <summary>
        /// Build every line that has a space, and every line that had one, so the text view knows their real heights.
        /// It only learns a line's height by building it, which it does for the lines on screen; until then it counts
        /// one line's height. Unprimed, a side would be shorter than it is, and the two sides, scrolled to the same
        /// offset, wouldn't line up.
        /// </summary>
        private void Prime()
        {
            _primeQueued = false;
            var textView = Editor.TextArea.TextView;
            if (textView.Document is not { } document)
                return;
            if (!textView.VisualLinesValid || textView.Bounds.Width <= 0)
            {
                _primeWaiting = true;   // not laid out yet (a tab not shown): VisualLinesChanged calls us again
                return;
            }
            _primeWaiting = false;

            var lines = new List<DocumentLine>();
            for (var number = 1; number <= document.LineCount; number++)
                if (_spacers.HasSpace(number))
                    lines.Add(document.GetLineByNumber(number));
            foreach (var line in _primed.Concat(lines))
                if (!line.IsDeleted)
                    textView.GetOrConstructVisualLine(line);
            _primed = lines;
            textView.InvalidateMeasure();
        }

        /// <summary>A right click outside the selection moves the caret there first (as the editor does), so the menu is about that spot.</summary>
        private void OnRightPressed(object? sender, PointerPressedEventArgs e)
        {
            var textView = Editor.TextArea.TextView;
            if (!e.GetCurrentPoint(textView).Properties.IsRightButtonPressed
                || textView.GetPosition(e.GetPosition(textView) + textView.ScrollOffset) is not { } position)
                return;
            var offset = Editor.Document.GetOffset(position.Location);
            var selection = Editor.TextArea.Selection;
            if (!selection.IsEmpty && selection.Segments.Any(segment => segment.StartOffset <= offset && offset <= segment.EndOffset))
                return;
            Editor.TextArea.ClearSelection();
            Editor.TextArea.Caret.Position = position;
        }

        public void Dispose() => TextMate.Dispose();
    }
}
