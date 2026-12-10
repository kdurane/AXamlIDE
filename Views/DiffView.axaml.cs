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
/// A diff tab (DataContext: <see cref="DiffDockable"/>): the two versions side by side in read-only editors,
/// with syntax colours, each side's own line numbers, coloured added/removed lines, and scrolling kept together.
/// While its tab is the active one it takes the Edit menu's actions an editor would (Find, Copy, Select All,
/// next/previous change), on the side last clicked into: each side has its own find panel, as in Visual Studio.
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
        _left.Dispose();
        _right.Dispose();
    }

    private void OnDiffPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiffDockable.Diff))
            Show();
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e) => ApplySettings();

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

    /// <summary>Show the latest diff, keeping the scroll position (it reloads on every save).</summary>
    private void Show()
    {
        if (_diff.Diff is not { } diff)
            return;
        var offset = LeftEditor.VerticalOffset;
        _left.Show(diff.Left);
        _right.Show(diff.Right);
        OverviewRuler.Diff = diff;
        LeftEditor.ScrollToOffset(LeftEditor.HorizontalOffset, offset);
        RightEditor.ScrollToOffset(RightEditor.HorizontalOffset, offset);
    }

    // Both sides have the same lines (filler included), so the same offset shows the same place.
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

    private void GoToChange(bool forward)
    {
        var current = _focused.TextArea.Caret.Line - 1;   // both sides have the same lines
        if (_diff.NextChange(current, forward) is not { } line)
            return;
        foreach (var editor in new[] { LeftEditor, RightEditor })
        {
            editor.TextArea.Caret.Line = line + 1;
            editor.TextArea.Caret.Column = 1;
        }
        LeftEditor.ScrollToLine(line + 1);
    }

    /// <summary>An editor action from a menu or key binding (see EditorCommands), while this is the tab in use.</summary>
    public void Receive(EditorActionMessage message)
    {
        if (!_diff.IsCurrent)
            return;
        switch (message.Action)
        {
            case EditorAction.Find:
            case EditorAction.Replace:   // read-only sides: Replace is Find
                OpenSearchPanel();
                break;
            case EditorAction.Copy: _focused.Copy(); break;
            case EditorAction.SelectAll: _focused.SelectAll(); break;
            case EditorAction.NextChange: GoToChange(forward: true); break;
            case EditorAction.PreviousChange: GoToChange(forward: false); break;
        }
    }

    /// <summary>Ctrl+F: the focused side's find panel, searching for its selected text when there is some.</summary>
    private void OpenSearchPanel()
    {
        if (_focused.SearchPanel is not { } panel)
            return;
        if (_focused.SelectionLength > 0 && !_focused.SelectedText.Contains('\n'))
            panel.SearchPattern = _focused.SelectedText;
        panel.IsReplaceMode = false;
        panel.Open();
        Dispatcher.UIThread.Post(panel.Reactivate, DispatcherPriority.Input);
    }

    // ------------------------------------------------------------- right-click menu (SideMenu)

    /// <summary>The menu acts on the side it opened on; Copy only with something selected.</summary>
    private void OnContextMenuOpening(object? sender, EventArgs e)
    {
        if (sender is FlyoutBase { Target: TextEditor editor })
            _focused = editor;
        CopyMenuItem.IsEnabled = _focused.SelectionLength > 0;
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e) => ApplicationCommands.Copy.Execute(null, _focused.TextArea);

    private void OnFindClick(object? sender, RoutedEventArgs e) => OpenSearchPanel();

    private void OnSelectAllClick(object? sender, RoutedEventArgs e) => ApplicationCommands.SelectAll.Execute(null, _focused.TextArea);

    /// <summary>One side: its editor, TextMate colouring, line backgrounds and line numbers.</summary>
    private sealed class Side : IDisposable
    {
        private readonly DiffLineRenderer _renderer;
        private readonly DiffLineNumberMargin _numbers = new();

        public Side(TextEditor editor, bool isLeft, EditorGrammars grammars, string filePath)
        {
            Editor = editor;
            _renderer = new DiffLineRenderer(isLeft);
            editor.TextArea.TextView.BackgroundRenderers.Add(_renderer);
            editor.TextArea.LeftMargins.Insert(0, _numbers);
            editor.TextArea.TextView.AddHandler(InputElement.PointerPressedEvent, OnRightPressed, RoutingStrategies.Tunnel);

            TextMate = editor.InstallTextMate(grammars);
            TextMate.AppliedTheme += (_, installation) =>
            {
                TextMateController.ApplyBrushAction(installation, "editor.background", brush => editor.Background = brush);
                TextMateController.ApplyBrushAction(installation, "editor.foreground", brush => editor.Foreground = brush);
                if (!TextMateController.ApplyBrushAction(installation, "editorLineNumber.foreground", brush => _numbers.Foreground = brush))
                    _numbers.Foreground = editor.Foreground;
            };
            if (grammars.ScopeForFile(filePath) is { } scope)
                TextMate.SetGrammar(scope);
        }

        public TextEditor Editor { get; }
        public TextMate.Installation TextMate { get; }

        public void Show(IReadOnlyList<DiffLine> lines)
        {
            _renderer.Lines = lines;
            _numbers.Lines = lines;
            Editor.Text = string.Join("\n", lines.Select(line => line.Text));
            Editor.TextArea.TextView.Redraw();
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
