using System;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.TextMate;
using AXamlIDE.Editor;
using AXamlIDE.Editor.CodeActions;
using AXamlIDE.Editor.CodeCompletion;
using AXamlIDE.Editor.CodeLens;
using AXamlIDE.Editor.ColorSwatches;
using AXamlIDE.Editor.Commenting;
using AXamlIDE.Editor.Debugging;
using AXamlIDE.Editor.Folding;
using AXamlIDE.Editor.GhostText;
using AXamlIDE.Editor.GitChanges;
using AXamlIDE.Editor.Highlighting;
using AXamlIDE.Editor.Hover;
using AXamlIDE.Editor.Indentation;
using AXamlIDE.Editor.InlayHints;
using AXamlIDE.Editor.Navigation;
using AXamlIDE.Editor.SignatureHelp;
using AXamlIDE.Editor.StickyScroll;
using AXamlIDE.Editor.Snippets;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Commenting;
using AXamlIDE.Services.Editor;
using AXamlIDE.Services.Git;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Settings;
using AXamlIDE.Services.Typing;
using AXamlIDE.Shell;
using CommunityToolkit.Mvvm.Messaging;
using Dock.Avalonia.Controls;

namespace AXamlIDE.Views;

/// <summary>
/// The editor, as a pane. Owns the TextEditor, its margins and renderers, TextMate, and every
/// editor feature controller (completion, hover, folding, navigation...).
///
/// There is one per open document (each tab owns its editor, so a tab can be dragged to another
/// window with its editor state). Several can be visible at once, in different windows, so:
///   - editor actions (EditorActionMessage) only run in the pane showing DocumentManager.Active;
///   - navigation is asked of the document (OpenDocument.Reveal), and this pane applies it.
///
/// Inputs:   Initialize(services) and SetDocument(doc) once, document reveal requests, and messages
///           (editor actions, diagnostics changed).
/// Outputs:  messages only (StatusMessage, EditorStateChangedMessage).
/// It holds no reference to MainWindow or any view model.
/// </summary>
public partial class EditorPaneView : UserControl,
    IRecipient<DiagnosticsChangedMessage>, IRecipient<EditorActionMessage>
{
    private EditorContext _ctx = null!;
    private IEditorSettings _settings = null!;
    private EditorServices _services = null!;
    private EditorGrammars _grammars = null!;
    private readonly DiagnosticRenderer _diagnosticRenderer = new();
    private readonly UnnecessaryCodeColorizer _unnecessaryCode = new();
    private BreakpointMargin? _breakpointMargin;
    private TextMateController _textMateController = null!;
    private FoldingController _folding = null!;
    private StickyScrollController _stickyScroll = null!;
    private OccurrenceController _occurrences = null!;
    private HoverController _hover = null!;
    private CodeLensController _codeLens = null!;
    private SemanticHighlightController _semanticHighlighting = null!;
    private InlayHintController _inlayHints = null!;
    private GitChangeController _gitChanges = null!;
    private GitChangePeek _gitPeek = null!;
    private ConflictRenderer _conflicts = null!;

    static EditorPaneView()
    {
        // Clicking a document tab leaves the keyboard focus on the tab itself (Dock's DocumentTabStripItem). Switching
        // tabs focuses the new editor anyway (FocusIfSwitchedTo), but clicking the tab already selected didn't, so the
        // caret stayed hidden. The focus belongs in the editor, once the click
        // is over. Not on the press: taking the focus then stopped Dock switching to the clicked tab.
        PointerReleasedEvent.AddClassHandler<DocumentTabStripItem>((item, _) =>
            Dispatcher.UIThread.Post(() => FocusEditorOfTab(item), DispatcherPriority.Background), handledEventsToo: true);
    }

    private static void FocusEditorOfTab(DocumentTabStripItem item)
    {
        if (!item.IsSelected || !item.IsFocused)
            return;   // not the tab shown, or the focus has already gone somewhere (the editor, a renamed tab...)
        var view = item.FindAncestorOfType<DocumentControl>()?.GetVisualDescendants()
            .OfType<EditorPaneView>().FirstOrDefault(v => v.IsEffectivelyVisible);
        view = view?.ActingView ?? view;
        view?.Editor.TextArea.Focus();
    }

    // ------------------------------------------------------------- split editor

    // Per document, the view of a split editor the user was last in: it takes the menus' and keys' actions,
    // navigation and the caret the rest of the IDE follows. No entry: the tab's first view.
    private static readonly System.Collections.Generic.Dictionary<OpenDocument, EditorPaneView> s_focusedViews = [];

    // A split's second view keeps its own scroll position (the document's saved one is the first view's).
    private double _ownVerticalOffset, _ownHorizontalOffset;

    /// <summary>
    /// This is the view of its document that acts: the one the user was last in when its tab is split, else the
    /// only one. Editor actions, reveals, and the document's caret and selection come from it alone.
    /// </summary>
    public bool IsActingView
        => _ctx?.Active is { } document
           && (s_focusedViews.TryGetValue(document, out var focused) ? ReferenceEquals(focused, this) : !_ctx.IsSplitView);

    /// <summary>The view of this one's document that acts (this one, or its split partner when that was focused last).</summary>
    private EditorPaneView ActingView
        => _ctx?.Active is { } document && s_focusedViews.TryGetValue(document, out var focused) ? focused : this;

    public EditorPaneView()
    {
        InitializeComponent();

        // Dock takes a background tab's view off screen and puts it back when shown. Keep its scroll
        // position across that, and apply any reveal asked for while it was off screen.
        DetachedFromVisualTree += (_, _) => SaveViewState();
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(RestoreViewState, DispatcherPriority.Loaded);

        // The editor makes its search panel when its template is applied; it draws on our overlay, above sticky scroll.
        Editor.TemplateApplied += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (Editor.SearchPanel is { } panel)
                panel.Overlay = SearchOverlay;
        });
    }

    // Feature controllers. Private: the outside world reaches the editor through
    // Initialize / SetDocument / Shutdown and messages (EditorActionMessage, navigation...).
    private TextMate.Installation _textMate = null!;
    private DebugValuesController _debugValues = null!;
    private ExceptionHelperController _exceptionHelper = null!;
    private NavigationCommands _navigation = null!;
    private CodeActionController _codeActions = null!;
    private AutoUsingController _autoUsings = null!;
    private SignatureHelpController _signatureHelp = null!;
    private CompletionController _completion = null!;
    private SnippetController _snippets = null!;
    private CommentController _comments = null!;
    private LineEditController _lines = null!;
    private SelectionRangeController _selectionRanges = null!;
    private MultiCaretController _carets = null!;

    // ------------------------------------------------------------- initialise

    /// <summary>
    /// Call once, from whoever creates the pane (DocumentView).
    /// </summary>
    /// <param name="splitView">This is the second view of a split tab (see <see cref="EditorContext.IsSplitView"/>).</param>
    public void Initialize(EditorServices services, bool splitView = false)
    {
        _settings = services.Settings;
        _services = services;
        _grammars = services.Grammars;
        _ctx = new EditorContext(Editor, services.Settings, services.Xaml, services.Documents, services.Languages, services.Messenger, services.CodeHighlighter)
        {
            IsSplitView = splitView
        };

        Editor.TextArea.TextView.BackgroundRenderers.Add(_diagnosticRenderer);
        _occurrences = new OccurrenceController(_ctx);
        _gitChanges = new GitChangeController(_ctx, services.Git, services.GitStatus);
        OverviewRuler.Attach(_ctx, _occurrences, _gitChanges, new FindMarksController(_ctx));

        // Our own selection drawing (a selected line break is a space wide); added after the occurrences so it's drawn over them.

        // More carets than AvaloniaEdit's one (Alt+click, Add Next Match...).
        _carets = new MultiCaretController(_ctx);

        Editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (_ctx.Active is { } active && IsActingView)
                active.CaretOffset = Editor.CaretOffset;
            _ctx.Messenger.Send(new EditorStateChangedMessage());
        };
        Editor.TextArea.SelectionChanged += (_, _) =>
        {
            if (_ctx.Active is { } active && IsActingView)
                active.Selection = (Editor.SelectionStart, Editor.SelectionLength);
        };

        // Typing or clicking in an editor makes its tab the selected one, in whichever window it is. Not when its tab
        // is already on its way out: a menu closing hands the focus back to the editor it came from, and its item may
        // just have put another tab in front (Manage NuGet Packages..., a visualizer), which this would undo.
        Editor.TextArea.GotFocus += (_, _) =>
        {
            if (_ctx.Active is not { } focused)
                return;
            if (_ctx.IsSplitView || s_focusedViews.ContainsKey(focused))
            {
                s_focusedViews[focused] = this;   // the split's views take turns acting
                focused.CaretOffset = Editor.CaretOffset;
                focused.Selection = (Editor.SelectionStart, Editor.SelectionLength);
            }
            if (!IsTabBehind())
                _services.Documents.Activate(focused);
        };

        // Keep the document's scroll position current (it is saved with the workspace session).
        Editor.TextArea.TextView.ScrollOffsetChanged += (_, _) =>
        {
            if (_ctx.IsSplitView)
                return;
            if (_ctx.Active is { } scrolled && TopLevel.GetTopLevel(this) is not null)
            {
                scrolled.VerticalOffset = Editor.VerticalOffset;
                scrolled.HorizontalOffset = Editor.HorizontalOffset;
            }
        };

        Editor.HorizontalScrollBarVisibility = ScrollBarVisibility.Visible;

        Editor.Options.EnableTextDragDrop = true;
        Editor.Options.CompletionAcceptAction = CompletionAcceptAction.DoubleTapped;

        // Tunnel: seen before the editor's ScrollViewer, so Ctrl+wheel zooms without scrolling too.
        Editor.AddHandler(PointerWheelChangedEvent, OnPointerWheelChanged, RoutingStrategies.Tunnel);
        // A right-click puts the caret where it was clicked (unless it's in the selection): the menu's
        // Run To Cursor, Rename, Add Watch... are then about the clicked spot.
        Editor.TextArea.TextView.AddHandler(PointerPressedEvent, OnTextRightPressed, RoutingStrategies.Tunnel);


        _breakpointMargin = new BreakpointMargin();
        _breakpointMargin.SettingsRequested += (line, actions, inserted) => EditBreakpointSettingsAsync(line, actions, inserted).Forget();
        Editor.TextArea.LeftMargins.Insert(0, _breakpointMargin);

        _codeActions = new CodeActionController(_ctx, services.WorkspaceEdits, services.XamlQuickFixes); // inserts its margin at index 1
        _autoUsings = new AutoUsingController(_ctx, services.WorkspaceEdits);
        // After the line numbers; the folding arrows are added after it when a document is attached.
        var gitMargin = new GitChangeMargin(_gitChanges);
        Editor.TextArea.LeftMargins.Add(gitMargin);
        _gitPeek = new GitChangePeek(_ctx, _gitChanges, gitMargin, GitChangePopup, GitChangeTitle, GitChangeOldText, GitChangeOldBorder,
            GitChangePrevious, GitChangeNext, GitChangeRevert);
        _conflicts = new ConflictRenderer(_ctx);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_conflicts);
        _hover = new HoverController(_ctx, _codeActions, HoverPopup, new DataTips(services.DebugSnapshots, services.Messenger, services.Clipboard));
        _codeLens = new CodeLensController(_ctx, services.Navigation, services.Git, services.GitStatus, ReferencesPopup, ReferencesTree, ReferencesTitle);
        // Not kept in fields: these wire themselves only to this editor and its document, never to anything app-wide,
        // so they go with it. Anything that hooks a service or setting needs a field and a Dispose in Shutdown.
        _ = new ColorSwatchController(_ctx, ColorPopup, ColorPicker);
        _signatureHelp = new SignatureHelpController(_ctx);
        var ghostText = new GhostTextController(_ctx);   // before snippets: its Tab goes first
        _snippets = new SnippetController(_ctx, services.Snippets, services.Dialogs);
        _completion = new CompletionController(_ctx, _hover, _snippets);
        _autoUsings.IsCompletionOpen = () => _completion.IsOpen;
        _snippets.IsCompletionOpen = () => _completion.IsOpen;
        _ = new TypingController(_ctx, _hover, _completion, _signatureHelp, ghostText);
        _debugValues = new DebugValuesController(_ctx, services.DebugSnapshots, _breakpointMargin);
        _exceptionHelper = new ExceptionHelperController(_ctx, services.DebugSnapshots, EditorOverlay, services.Messenger, services.Clipboard, services.Dialogs);
        _navigation = new NavigationCommands(_ctx, services.Dialogs, services.WorkspaceEdits, services.Navigation, services.Workspace);
        // The hover card's link: Go to Definition works from the caret, so the caret goes to the hovered word first.
        _hover.GoToDefinition = offset =>
        {
            Editor.CaretOffset = offset;
            _navigation.GoToDefinitionAsync().Forget();
        };
        _selectionRanges = new SelectionRangeController(_ctx);
        _folding = new FoldingController(_ctx);
        _stickyScroll = new StickyScrollController(_ctx, _folding, StickyHost, StickyLines);
        _ = new IndentationController(_ctx);
        _ = new WhitespaceSelectionController(_ctx);
        _ = new ScrollAnchorController(_ctx);
        _ = new LinkedTagController(_ctx);
        _comments = new CommentController(_ctx);
        _lines = new LineEditController(_ctx);

        _textMate = Editor.InstallTextMate(_grammars);
        _textMateController = new TextMateController(_ctx, _textMate, _grammars, _breakpointMargin);
        _semanticHighlighting = new SemanticHighlightController(_ctx, _grammars);   // after TextMate: drawn over its colours
        // Pinned sticky lines far above the screen get the server's colours too, and show them when they come.
        _semanticHighlighting.ExtraLines = () => _stickyScroll.PinnedLines;
        _stickyScroll.PinnedLinesChanged += _semanticHighlighting.ExtraLinesChanged;
        _semanticHighlighting.ColorsShown += _stickyScroll.Recolor;
        Editor.TextArea.TextView.LineTransformers.Add(_unnecessaryCode);   // last: fades the colours both of those chose
        _inlayHints = new InlayHintController(_ctx);

        // Settings are observed here, so nobody has to call ApplyEditorSettings from outside.
        _settings.PropertyChanged += OnSettingsChanged;
        _ctx.Messenger.RegisterAll(this);
        ApplyEditorSettings();
        ApplyTheme();
    }

    public void Shutdown()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        _ctx.Messenger.UnregisterAll(this);
        if (_ctx.Active is { } document)
        {
            document.RevealRequested -= OnRevealRequested;
            ForgetFocus(document);
        }
        _debugValues.Dispose();
        _exceptionHelper.Dispose();
        _breakpointMargin?.SetDocument(null);
        // Let go of the document: a split's other view (or a diff) can keep it open, and its Changed event
        // would keep this whole editor alive through the controllers and the search panel hooked to it.
        _ctx.Detach();
        Editor.Document = new TextDocument();
        _ctx.Attach(null);
        _stickyScroll.Dispose();
        _folding.Dispose();
        _textMate.Dispose();
        _codeLens.Dispose();
        _semanticHighlighting.Dispose();
        _inlayHints.Dispose();
        _gitChanges.Dispose();
    }

    // ------------------------------------------------------------ the one direct input

    /// <summary>
    /// The document this pane shows (null = none). Each pane is made for one document, but swapping
    /// is supported: the view state of the document being left is saved and restored on return.
    /// </summary>
    public void SetDocument(OpenDocument? doc)
    {
        _hover.Hide(resetOffset: true);

        if (_ctx.Active is { } prev) // save view state of the tab we're leaving
        {
            prev.CaretOffset = Editor.CaretOffset;
            prev.VerticalOffset = Editor.VerticalOffset;
            prev.HorizontalOffset = Editor.HorizontalOffset;
            prev.RevealRequested -= OnRevealRequested;
            ForgetFocus(prev);
        }

        // FoldingManager installs document-bound generators; detach them while
        // the old document is still attached to the editor.
        _ctx.Detach();

        _breakpointMargin?.SetDocument(doc);

        if (doc is null)
        {
            Editor.Document = new TextDocument();
            Editor.IsReadOnly = false;
            _diagnosticRenderer.Segments = null;
            _unnecessaryCode.Document = null;
            _ctx.Attach(null);
            _textMateController.SetGrammarForFile("");
            return;
        }

        Editor.Document = doc.Document; // TextMate re-binds on DocumentChanged
        Editor.IsReadOnly = doc.IsReadOnly;
        _ctx.Attach(doc);
        _diagnosticRenderer.Segments = doc.Diagnostics;
        _unnecessaryCode.Document = doc;
        _textMateController.SetGrammarForFile(doc.Path);
        Editor.CaretOffset = Math.Min(doc.CaretOffset, doc.Document.TextLength);
        if (!_ctx.IsSplitView)
            doc.Selection = default;   // the editor doesn't bring a tab's selection back
        _ownVerticalOffset = doc.VerticalOffset;   // a split's second view starts where the first one is
        _ownHorizontalOffset = doc.HorizontalOffset;
        doc.RevealRequested += OnRevealRequested;

        // Scrolling needs a layout pass first. A pending reveal wins over the saved scroll position.
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_ctx.Active, doc))
                return;
            if (doc.PendingReveal is not null && IsActingView)
            {
                ApplyPendingReveal();
                return;
            }

            Editor.ScrollToOffset(doc.HorizontalOffset, doc.VerticalOffset);
        }, DispatcherPriority.Loaded);

        if (ReferenceEquals(doc, _services.Documents.Active) && !_ctx.IsSplitView)
            Editor.TextArea.Focus();
    }

    // ------------------------------------------------------ view state

    // This view is going (or leaving the document): the split's other view acts again.
    private void ForgetFocus(OpenDocument document)
    {
        if (s_focusedViews.TryGetValue(document, out var focused) && ReferenceEquals(focused, this))
            s_focusedViews.Remove(document);
        else if (_ctx.IsSplitView)
            s_focusedViews.Remove(document);   // the first view acts alone again
    }

    private void SaveViewState()
    {
        if (_ctx?.Active is not { } document)
            return;
        if (_ctx.IsSplitView)
        {
            _ownVerticalOffset = Editor.VerticalOffset;
            _ownHorizontalOffset = Editor.HorizontalOffset;
            return;
        }
        document.CaretOffset = Editor.CaretOffset;
        document.VerticalOffset = Editor.VerticalOffset;
        document.HorizontalOffset = Editor.HorizontalOffset;
    }

    private void RestoreViewState()
    {
        if (_ctx?.Active is not { } document || TopLevel.GetTopLevel(this) is null)
            return;
        if (document.PendingReveal is not null && IsActingView)
        {
            ApplyPendingReveal();
            return;
        }

        if (_ctx.IsSplitView)
            Editor.ScrollToOffset(_ownHorizontalOffset, _ownVerticalOffset);
        else
            Editor.ScrollToOffset(document.HorizontalOffset, document.VerticalOffset);
        if (IsActingView)
            FocusIfSwitchedTo(TopLevel.GetTopLevel(this));
    }

    /// <summary>This editor's tab isn't the front one of its tab strip any more (still on screen until the next layout).</summary>
    private bool IsTabBehind()
        => this.FindAncestorOfType<DocumentView>()?.DataContext is ViewModels.DocumentDockable { Owner: Dock.Model.Core.IDock owner } tab
           && owner.ActiveDockable is not null
           && !ReferenceEquals(owner.ActiveDockable, tab);

    /// <summary>
    /// The tab was switched to (its tab clicked, Ctrl+Tab, or the tab before it closed): put the keyboard focus in
    /// the editor, so the caret shows and typing goes there. Not when the
    /// focus is in another panel, such as a single click in the Explorer opening a file: that keeps the focus there.
    /// </summary>
    private void FocusIfSwitchedTo(TopLevel? topLevel)
    {
        if (topLevel?.FocusManager?.GetFocusedElement() is not Visual focused
            || ReferenceEquals(focused, topLevel)
            || !focused.IsAttachedToVisualTree()   // the editor of the tab switched away from
            || focused.FindAncestorOfType<DocumentTabStrip>(includeSelf: true) is not null)
            Editor.TextArea.Focus();
    }

    // ------------------------------------------------------ reveal (navigation)

    private void OnRevealRequested()
        => Dispatcher.UIThread.Post(ApplyPendingReveal, DispatcherPriority.Loaded);

    /// <summary>Select, scroll to and focus the range the document asked to reveal (once on screen).</summary>
    private void ApplyPendingReveal()
    {
        if (_ctx.Active is not { } document || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;   // not on screen: stays pending until this pane is shown
        if (!IsActingView)
            return;   // the split's other view shows it
        if (document.TakePendingReveal() is not { } reveal)
            return;

        Editor.Select(reveal.Offset, reveal.Length);
        var caret = Editor.TextArea.Caret;
        Editor.ScrollTo(caret.Line, caret.Column);

        if (topLevel is Window { IsActive: false } window)
            window.Activate();   // the tab may be in another (floating) window
        Editor.TextArea.Focus();
    }

    // ------------------------------------------------------ reacting to the outside

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IEditorSettings.SelectedTheme))
            ApplyTheme();
        else if (e.PropertyName == nameof(IEditorSettings.Features))
            _ctx.RaiseFeaturesChanged();
        else
            ApplyEditorSettings();
    }

    private void ApplyTheme()
    {
        var theme = _grammars.LoadTheme(_settings.SelectedTheme);
        _textMate.SetTheme(theme);
        _semanticHighlighting.SetTheme(theme);
    }

    private void ApplyEditorSettings()
    {
        Editor.FontFamily = new FontFamily(EditorSettings.ResolveFontFamily(_settings.EditorFontFamily, _settings.FontLigatures));
        Editor.FontSize = _settings.EditorFontSize;
        Editor.ShowLineNumbers = _settings.ShowLineNumbers;
        Editor.Options.HighlightCurrentLine = _settings.HighlightCurrentLine;
        Editor.WordWrap = _settings.WordWrap;
        Editor.Options.ShowSpaces = _settings.ShowWhitespace;
        Editor.Options.ShowTabs = _settings.ShowWhitespace;
        Editor.Options.ShowEndOfLine = _settings.ShowWhitespace;
        Editor.Options.AllowScrollBelowDocument = _settings.ScrollPastLastLine > 0;
        Editor.Options.ScrollBelowDocumentLines = _settings.ScrollPastLastLine;
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);   // so toggling the setting shows at once
    }

    /// <summary>The active document's diagnostics changed: redraw squiggles, faded code, lightbulbs and the overview ruler.</summary>
    public void Receive(DiagnosticsChangedMessage message)
    {
        var document = message.Document;
        if (!ReferenceEquals(document, _ctx.Active)) return;
        _codeActions.RefreshMargin(document);
        _autoUsings.DiagnosticsChanged();
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        _unnecessaryCode.Refresh(Editor.TextArea.TextView);
        OverviewRuler.Refresh();
        _ctx.Messenger.Send(new EditorStateChangedMessage());
    }

    /// <summary>An editor action from a menu or key binding (see EditorCommands).</summary>
    public void Receive(EditorActionMessage message)
    {
        if (!ReferenceEquals(_ctx.Active, _services.Documents.Active))
            return;   // another pane shows the selected tab
        if (_ctx.Active is not null && !IsActingView)
            return;   // the split's other view was the last one used
        if (_ctx.Active is null && message.Action is not (EditorAction.QuickOpen or EditorAction.WorkspaceSymbols))
            return;   // no file in front (a diff tab, say, which takes Find and Copy itself)

        switch (message.Action)
        {
            case EditorAction.GoToDefinition: _navigation.GoToDefinitionAsync().Forget(); break;
            case EditorAction.FindReferences: _navigation.FindReferencesAsync().Forget(); break;
            case EditorAction.GoToImplementation: _navigation.GoToImplementationAsync().Forget(); break;
            case EditorAction.GoToTypeDefinition: _navigation.GoToTypeDefinitionAsync().Forget(); break;
            case EditorAction.CallHierarchy: _navigation.ShowHierarchyAsync(HierarchyKind.Callers).Forget(); break;
            case EditorAction.TypeHierarchy: _navigation.ShowHierarchyAsync(HierarchyKind.DerivedTypes).Forget(); break;
            case EditorAction.ExpandSelection: _selectionRanges.ExpandAsync().Forget(); break;
            case EditorAction.ShrinkSelection: _selectionRanges.Shrink(); break;
            case EditorAction.AddNextMatch: _carets.AddNextMatch(); break;
            case EditorAction.SelectAllMatches: _carets.SelectAllMatches(); break;
            case EditorAction.AddCaretAbove: _carets.AddCaret(above: true); break;
            case EditorAction.AddCaretBelow: _carets.AddCaret(above: false); break;
            case EditorAction.AddCaretsToLineEnds: _carets.AddCaretsToLineEnds(); break;
            case EditorAction.FormatSelection:
                if (_ctx.Active is { } formatDocument)
                    _services.Languages.FormatRangeAsync(formatDocument, Editor.SelectionStart, Editor.SelectionStart + Editor.SelectionLength).Forget();
                break;
            case EditorAction.RenameSymbol: _navigation.RenameSymbolAsync().Forget(); break;
            case EditorAction.QuickOpen: _navigation.QuickOpenAsync().Forget(); break;
            case EditorAction.WorkspaceSymbols: _navigation.SearchWorkspaceSymbolsAsync().Forget(); break;
            case EditorAction.QuickActions: _codeActions.ShowCodeActionsAsync().Forget(); break;
            case EditorAction.SignatureHelp:
                if (_ctx.Active is { } document)
                    _signatureHelp.RequestAsync(document, triggerCharacter: null).Forget();
                break;
            case EditorAction.Completion:
                if (_ctx.Active is { } completionDocument && _ctx.Languages.ConnectionFor(completionDocument) is not null)
                    _completion.ShowCompletionAsync(completionDocument, triggerChar: null).Forget();
                break;
            case EditorAction.Undo: Editor.Undo(); break;
            case EditorAction.Redo: Editor.Redo(); break;
            case EditorAction.Cut: if (!_carets.Cut()) Editor.Cut(); break;
            case EditorAction.Copy: if (!_carets.Copy()) Editor.Copy(); break;
            case EditorAction.Paste: if (!_carets.Paste()) Editor.Paste(); break;
            case EditorAction.SelectAll: Editor.SelectAll(); break;
            case EditorAction.AddWatch: AddWatchAtCaret(); break;
            case EditorAction.InsertSnippet: _snippets.InsertFromListAsync().Forget(); break;
            case EditorAction.ToggleComment: _comments.Run(CommentMode.Toggle); break;
            case EditorAction.CommentSelection: _comments.Run(CommentMode.Comment); break;
            case EditorAction.UncommentSelection: _comments.Run(CommentMode.Uncomment); break;
            case EditorAction.Find: OpenSearchPanel(replace: false); break;
            case EditorAction.Replace: OpenSearchPanel(replace: true); break;
            case EditorAction.GoToLine: GoToLineAsync().Forget(); break;
            case EditorAction.NextChange: _gitPeek.Move(next: true); break;
            case EditorAction.PreviousChange: _gitPeek.Move(next: false); break;
            case EditorAction.RevertChange: _gitPeek.RevertAtCaret(); break;
            case EditorAction.AcceptCurrentChange: _conflicts.Resolve(ConflictChoice.Current); break;
            case EditorAction.AcceptIncomingChange: _conflicts.Resolve(ConflictChoice.Incoming); break;
            case EditorAction.AcceptBothChanges: _conflicts.Resolve(ConflictChoice.Both); break;
            case EditorAction.MoveLinesUp: RunLineEdit(LineEdits.MoveUp); break;
            case EditorAction.MoveLinesDown: RunLineEdit(LineEdits.MoveDown); break;
            case EditorAction.DuplicateLines: RunLineEdit(LineEdits.Duplicate); break;
            case EditorAction.DeleteLines: RunLineEdit(LineEdits.Delete); break;
            case EditorAction.JoinLines: RunLineEdit(LineEdits.Join); break;
            case EditorAction.MakeUppercase: RunLineEdit(LineEdits.ToUpper); break;
            case EditorAction.MakeLowercase: RunLineEdit(LineEdits.ToLower); break;
            case EditorAction.ToggleBreakpoint:
                if (_ctx.Active is { } breakpointDocument)
                    breakpointDocument.ToggleBreakpoint(Editor.TextArea.Caret.Line);
                break;
        }
    }

    /// <summary>A line command on the main caret; extra carets go first, as the commands work on one selection.</summary>
    private void RunLineEdit(System.Func<string, int, int, LineEdit?> edit)
    {
        _carets.Clear();
        _lines.Run(edit);
    }

    /// <summary>
    /// The margin's Conditions... and Actions...: Breakpoint Settings for the line's breakpoint, at
    /// the log message for Actions. Cancel keeps the old settings, and takes out a breakpoint the menu's Insert ...
    /// just added (<paramref name="inserted"/>).
    /// </summary>
    private async System.Threading.Tasks.Task EditBreakpointSettingsAsync(int line, bool actions, bool inserted)
    {
        if (_ctx.Active is not { } document || document.BreakpointAt(line) is not { } breakpoint)
            return;
        var settings = new ViewModels.BreakpointSettingsViewModel(
            $"{System.IO.Path.GetFileName(document.Path)}, line {line}", breakpoint, TracepointNote())
        {
            FocusLogMessage = actions
        };
        if (await _services.Dialogs.EditBreakpointSettingsAsync(settings))
            document.SetBreakpointSettings(line, settings.Condition, settings.HitCondition, settings.LogMessage);
        else if (inserted)
            document.ToggleBreakpoint(line);   // Insert Tracepoint... then Cancel: no plain breakpoint left behind
    }

    /// <summary>Why a tracepoint won't log with the debugger Settings picks here (netcoredbg can't), or null.</summary>
    private string? TracepointNote()
        => Services.Debugging.DebugAdapters.Choose(_settings.Features.Debugger).Adapter.Name == "netcoredbg"
            ? "netcoredbg is debugging here, and it can't log messages, so tracepoints are skipped. SharpDbg (with a .NET 11 runtime) runs them."
            : null;

    /// <summary>Ctrl+F / Ctrl+H: AvaloniaEdit's search panel, searching for the selected text when there is some.</summary>
    private void OpenSearchPanel(bool replace)
    {
        var panel = Editor.SearchPanel;
        if (panel is null)
            return;
        panel.Overlay ??= SearchOverlay;
        if (Editor.SelectionLength > 0 && !Editor.SelectedText.Contains('\n'))
            panel.SearchPattern = Editor.SelectedText;
        panel.IsReplaceMode = replace && !Editor.IsReadOnly;
        panel.Open();
        Dispatcher.UIThread.Post(panel.Reactivate, DispatcherPriority.Input);
    }

    /// <summary>Ctrl+G: the Go To Line box.</summary>
    private async System.Threading.Tasks.Task GoToLineAsync()
    {
        if (_ctx.Active is not { } document)
            return;
        var count = document.Document.LineCount;
        var current = document.Document.GetLineByOffset(Math.Min(document.CaretOffset, document.Document.TextLength)).LineNumber;
        var answer = await _services.Dialogs.PromptForTextAsync("Go To Line", $"Line number (1 - {count})", "Go", current.ToString());
        if (answer is null)
            return;
        if (!int.TryParse(answer.Trim(), out var line) || line < 1 || line > count)
        {
            _ctx.Status($"Enter a line number between 1 and {count}.");
            return;
        }
        _services.Navigation.ToLine(line);
    }

    // -------------------------------------------------------------- handlers

    // Wheel movement not yet turned into a size change (touchpads send many small deltas).
    private double _zoomDelta;

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Control)
            return;
        e.Handled = true;

        _zoomDelta += e.Delta.Y;
        if (Math.Abs(_zoomDelta) < 1)
            return;   // not a full notch yet

        var step = _zoomDelta > 0 ? 1 : -1;
        _zoomDelta = 0;
        _settings.EditorFontSize = Math.Clamp(_settings.EditorFontSize + step, 6, 72);
    }

    private void OnTextRightPressed(object? sender, PointerPressedEventArgs e)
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

    // Context-menu "Quick Actions..." (the View menu uses EditorCommands.QuickActions).
    private void OnContextMenuOpening(object? sender, EventArgs e)
    {
        var language = _ctx?.Active?.LanguageId;
        var csharp = language == LanguageIds.CSharp;
        RenameMenuItem.IsVisible = csharp;
        var navigates = language is LanguageIds.CSharp or LanguageIds.Axaml;
        GoToDefinitionMenuItem.IsVisible = FindReferencesMenuItem.IsVisible = NavigationSeparator.IsVisible = navigates;
        GoToImplementationMenuItem.IsVisible = GoToTypeDefinitionMenuItem.IsVisible = csharp;
        CallHierarchyMenuItem.IsVisible = TypeHierarchyMenuItem.IsVisible = csharp;
        FormatSelectionMenuItem.IsVisible = csharp && Editor.SelectionLength > 0;
        ToggleCommentMenuItem.IsVisible = language is LanguageIds.CSharp or LanguageIds.Axaml or LanguageIds.Xml;
        AddWatchMenuItem.IsVisible = csharp && _services.DebugSnapshots.Current is not null;
        RunToCursorMenuItem.IsVisible = ForceRunToCursorMenuItem.IsVisible = csharp;
        var paused = _services.DebugSnapshots.Current;
        SetNextStatementMenuItem.IsVisible = csharp && paused is not null;
        SetNextStatementMenuItem.IsEnabled = paused?.Debugger is Services.Debugging.DebugSession { Capabilities.GotoTargets: true };
        var line = Editor.TextArea.Caret.Line;
        RevertChangeMenuItem.IsVisible = _gitChanges.ChangeAt(line) is not null;
        ConflictMenuItem.IsVisible = _conflicts.ConflictAt(line) is not null;
    }

    private void OnRevertChangeClick(object? sender, RoutedEventArgs e) => _gitPeek.RevertAtCaret();

    private void OnAcceptCurrentClick(object? sender, RoutedEventArgs e) => _conflicts.Resolve(ConflictChoice.Current);

    private void OnAcceptIncomingClick(object? sender, RoutedEventArgs e) => _conflicts.Resolve(ConflictChoice.Incoming);

    private void OnAcceptBothClick(object? sender, RoutedEventArgs e) => _conflicts.Resolve(ConflictChoice.Both);

    private void OnAddWatchClick(object? sender, RoutedEventArgs e) => AddWatchAtCaret();

    // RunViewModel does it, at the caret's line (where the document says the caret is).
    private void OnRunToCursorClick(object? sender, RoutedEventArgs e) => _ctx.Messenger.Send(new RunToCursorMessage(Force: false));

    private void OnForceRunToCursorClick(object? sender, RoutedEventArgs e) => _ctx.Messenger.Send(new RunToCursorMessage(Force: true));

    private void OnSetNextStatementClick(object? sender, RoutedEventArgs e) => _ctx.Messenger.Send(new SetNextStatementMessage());

    private void OnInsertSnippetClick(object? sender, RoutedEventArgs e) => _snippets.InsertFromListAsync().Forget();

    private void OnToggleCommentClick(object? sender, RoutedEventArgs e) => _comments.Run(CommentMode.Toggle);

    /// <summary>Watch the selected text, or the expression at the caret (as a DataTip would show it).</summary>
    private void AddWatchAtCaret()
    {
        if (_ctx.Active is not { LanguageId: LanguageIds.CSharp } document)
            return;
        var expression = Editor.SelectionLength > 0 && !Editor.SelectedText.Contains('\n')
            ? Editor.SelectedText.Trim()
            : null;
        if (expression is null)
        {
            var caret = Editor.CaretOffset;
            var line = document.Document.GetLineByOffset(caret);
            var text = document.Document.GetText(line);
            var column = caret - line.Offset;
            // The caret sits after the word it's on when at its end: look one character back too.
            expression = (Services.Debugging.DebugExpressionLocator.Find(text, column)
                          ?? Services.Debugging.DebugExpressionLocator.Find(text, column - 1))?.Expression;
        }
        if (!string.IsNullOrWhiteSpace(expression))
            _ctx.Messenger.Send(new AddWatchMessage(expression));
    }

    private void OnRenameClick(object? sender, RoutedEventArgs e) => _navigation.RenameSymbolAsync().Forget();

    private void OnGoToDefinitionClick(object? sender, RoutedEventArgs e) => _navigation.GoToDefinitionAsync().Forget();

    private void OnGoToImplementationClick(object? sender, RoutedEventArgs e) => _navigation.GoToImplementationAsync().Forget();

    private void OnGoToTypeDefinitionClick(object? sender, RoutedEventArgs e) => _navigation.GoToTypeDefinitionAsync().Forget();

    private void OnFindReferencesClick(object? sender, RoutedEventArgs e) => _navigation.FindReferencesAsync().Forget();

    private void OnCallHierarchyClick(object? sender, RoutedEventArgs e) => _navigation.ShowHierarchyAsync(HierarchyKind.Callers).Forget();

    private void OnTypeHierarchyClick(object? sender, RoutedEventArgs e) => _navigation.ShowHierarchyAsync(HierarchyKind.DerivedTypes).Forget();

    private void OnFormatSelectionClick(object? sender, RoutedEventArgs e)
    {
        if (_ctx.Active is { } document)
            _services.Languages.FormatRangeAsync(document, Editor.SelectionStart, Editor.SelectionStart + Editor.SelectionLength).Forget();
    }

    private async void OnCodeActionsClick(object? sender, RoutedEventArgs e)
        => await _codeActions.ShowCodeActionsAsync();

    private void OnFormatClick(object? sender, RoutedEventArgs e)
    {
        if (_ctx.Active is { } document)
            _services.Languages.FormatDocumentAsync(document, reportUnchanged: true).Forget();
    }

    // Pure view concerns, fine to stay in code-behind.
    private void OnCopyClick(object? sender, RoutedEventArgs e)
        => ApplicationCommands.Copy.Execute(null, Editor.TextArea);

    private void OnCutClick(object? sender, RoutedEventArgs e)
        => ApplicationCommands.Cut.Execute(null, Editor.TextArea);

    private void OnPasteClick(object? sender, RoutedEventArgs e)
        => ApplicationCommands.Paste.Execute(null, Editor.TextArea);

    private void OnSelectAllClick(object? sender, RoutedEventArgs e)
        => ApplicationCommands.SelectAll.Execute(null, Editor.TextArea);
}
