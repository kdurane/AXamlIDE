namespace AXamlIDE.Models;

/// <summary>
/// The editor's helpers that people like to switch off: things that type for you, pop up, or add to what's shown.
/// All on by default. Errors and warnings aren't here on purpose: they always show.
///
/// Saved as it is in settings.json ("Features"); one missing from the file (added in a later version) keeps its default.
/// </summary>
public sealed record EditorFeatureSettings
{
    // ---- Typing

    /// <summary>Typing { adds the } (C#, and in an AXAML attribute value).</summary>
    public bool AutoCloseBraces { get; init; } = true;

    /// <summary>Enter inside a C# string splits it into two joined by +: <c>"ab" +</c> and <c>"cd"</c>.</summary>
    public bool SplitStringsOnEnter { get; init; } = true;

    /// <summary>Typing a quote or an opening bracket with text selected puts the pair around it.</summary>
    public bool SurroundSelection { get; init; } = true;

    /// <summary>Typing the > of an AXAML start tag adds its end tag.</summary>
    public bool AutoCloseXamlTags { get; init; } = true;

    /// <summary>Editing an AXAML tag's name edits its end (or start) tag's name too.</summary>
    public bool LinkedXamlTagEditing { get; init; } = true;

    /// <summary>Typing { after a property's name in a class suggests "get; set; }" in faded text; Tab takes it.</summary>
    public bool SuggestPropertyAccessors { get; init; } = true;

    /// <summary>Typing ; after "namespace X" makes the namespace file-scoped.</summary>
    public bool FileScopedNamespaceOnSemicolon { get; init; } = true;

    // ---- Indentation (an .editorconfig's indent_style / indent_size win over these)

    /// <summary>Spaces per indent level, and how wide a tab shows.</summary>
    public int IndentSize { get; init; } = 4;

    /// <summary>Tab and new lines indent with tabs rather than spaces.</summary>
    public bool IndentWithTabs { get; init; }

    /// <summary>A file that's already indented keeps its own tabs-or-spaces and size.</summary>
    public bool DetectIndentation { get; init; } = true;

    // ---- Formatting

    /// <summary>Typing } formats the block it closes (the language server's on-type formatting).</summary>
    public bool FormatBlockOnBrace { get; init; } = true;

    /// <summary>Typing ; formats the statement it ends.</summary>
    public bool FormatStatementOnSemicolon { get; init; } = true;

    /// <summary>Format-on-save includes AXAML (when format-on-save is on). Off: AXAML is formatted only by Format Document.</summary>
    public bool FormatXamlOnSave { get; init; } = true;

    /// <summary>Spaces per indent level when formatting AXAML. A project's Settings.XamlStyler "IndentSize" wins over it.</summary>
    public int XamlIndentSize { get; init; } = 4;

    // ---- Navigation

    /// <summary>
    /// Go to Definition and Find All References include code a source generator wrote (CommunityToolkit.Mvvm's
    /// commands and properties, Regex, JSON contexts). Off: F12 goes to what was written instead (the [RelayCommand]
    /// method, the [ObservableProperty] field, your half of a partial member) and the generated code is left out of
    /// Find All References; it's only shown when there's nothing else. On: it asks which one.
    /// </summary>
    public bool NavigateToGeneratedCode { get; init; }

    // ---- IntelliSense

    /// <summary>The completion list opens as a name is typed (else: Ctrl+Space, or after a '.').</summary>
    public bool CompletionWhileTyping { get; init; } = true;

    /// <summary>Completion offers types from namespaces that aren't imported yet, adding the using.</summary>
    public bool CompletionFromUnimportedNamespaces { get; init; } = true;

    /// <summary>
    /// A using is added by itself when a type or name typed or pasted in C# can't be found and only one namespace has it.
    /// </summary>
    public bool AddMissingUsings { get; init; } = true;

    /// <summary>Parameter info opens on '(' and ','. (Ctrl+Shift+Space still opens it.)</summary>
    public bool ParameterInfoWhileTyping { get; init; } = true;

    /// <summary>
    /// Snippets (class, prop, ctor...) are offered in the completion list.
    /// Insert Snippet (Ctrl+J) still lists them.
    /// </summary>
    public bool SnippetsInCompletion { get; init; } = true;

    /// <summary>Tab right after a snippet's shortcut ("prop" + Tab) expands it.</summary>
    public bool TabExpandsSnippets { get; init; } = true;

    /// <summary>Resting the pointer on a name shows what it is (Quick Info). Errors under the pointer still show.</summary>
    public bool QuickInfoOnHover { get; init; } = true;

    // ---- Code display

    /// <summary>Names are coloured by what they are (class, parameter, local...), not just by syntax.</summary>
    public bool SemanticHighlighting { get; init; } = true;

    /// <summary>The bar above the editor: Project | Type | Member drop-downs, a breadcrumb path, or nothing.</summary>
    public NavigationBarStyle NavigationBar { get; init; } = NavigationBarStyle.DropDowns;

    /// <summary>The navigation bar lists C# types and members A–Z; off, in the order they are in the file.</summary>
    public bool SortNavigationBarByName { get; init; } = true;

    /// <summary>The class, method and block header lines stay at the top of the editor while scrolling through them.</summary>
    public bool StickyScroll { get; init; } = true;

    /// <summary>The most header lines sticky scroll shows (1 to 10).</summary>
    public int StickyScrollMaxLines { get; init; } = 5;

    /// <summary>Document tabs that don't fit wrap onto more rows instead of scrolling in one row.</summary>
    public bool WrapDocumentTabs { get; init; }

    /// <summary>"3 references" above declarations (C#).</summary>
    public bool CodeLens { get; init; } = true;

    /// <summary>With CodeLens: who last changed each member, and when ("Kieron, 28 days ago"), from Git.</summary>
    public bool CodeLensAuthor { get; init; } = true;

    /// <summary>Parameter names before literal arguments: Process(force: true).</summary>
    public bool InlayParameterHints { get; init; } = true;

    /// <summary>The types behind var, lambda parameters and new().</summary>
    public bool InlayTypeHints { get; init; } = true;

    /// <summary>Other places the selected text appears are highlighted.</summary>
    public bool HighlightSelectionOccurrences { get; init; } = true;

    /// <summary>The other uses of the C# symbol at the caret are highlighted (the language server finds them; writes stand out).</summary>
    public bool HighlightSymbolUses { get; init; } = true;

    /// <summary>A swatch beside colour values, which opens a colour picker.</summary>
    public bool ColorSwatches { get; init; } = true;

    // ---- Code analysis

    /// <summary>
    /// Every file in the solution is analysed, not just the open ones: the Problems list and the status bar show the
    /// errors in closed files too. Off by default: on a big
    /// solution it keeps the language server busy and uses a lot of memory.
    /// </summary>
    public bool SolutionWideAnalysis { get; init; }

    /// <summary>
    /// Run Code Analysis on Solution also lists public and internal code nothing in the solution uses (AX0001). Off by
    /// default: it can't see what XAML, reflection or report templates use, so some of what it lists is used.
    /// </summary>
    public bool FindUnusedCode { get; init; }

    // ---- AXAML checks (XamlLint)

    /// <summary>AX1001: a {Binding} with no x:DataType above it (not compiled: a wrong path only shows at runtime).</summary>
    public bool XamlCheckMissingDataType { get; init; } = true;

    /// <summary>AX1002: a colour written into a view (Background="#2D2D30") rather than a theme resource.</summary>
    public bool XamlCheckHardcodedColors { get; init; } = true;

    /// <summary>AX1003: a button showing only an icon, with no AutomationProperties.Name for screen readers.</summary>
    public bool XamlCheckIconButtonNames { get; init; } = true;

    /// <summary>The AXAML checks as XamlLint takes them.</summary>
    public Services.Xaml.XamlLintRules XamlLintRules()
        => new(XamlCheckMissingDataType, XamlCheckHardcodedColors, XamlCheckIconButtonNames);

    // ---- Solution Explorer

    /// <summary>
    /// The explorer selects the file of the tab being edited, opening folders to show it. Off by default.
    /// Off, the header's Sync with Active Document does it on demand.
    /// </summary>
    public bool TrackActiveItem { get; init; }

    // ---- Debugging

    /// <summary>"name = value" at the end of the lines around the current statement while paused.</summary>
    public bool InlineDebugValues { get; init; } = true;

    /// <summary>
    /// Just My Code: stepping and stops stay in the project's own code. Off, Step Into goes into
    /// the framework and packages too, and Call Stack lists their frames; with SharpDbg their code is decompiled to
    /// read and step through (DecompiledSources). Takes effect when debugging next starts.
    /// </summary>
    public bool JustMyCode { get; init; } = true;

    /// <summary>Break as soon as any exception is thrown; off: only when user code doesn't handle it.</summary>
    public bool BreakOnAllExceptions { get; init; }

    /// <summary>
    /// Keep each workspace's breakpoints when the IDE closes (in its .axamlide/workspace.json).
    /// Off, they last until the workspace is closed. Either way a closed file keeps its breakpoints.
    /// </summary>
    public bool RememberBreakpoints { get; init; } = true;

    /// <summary>Which debugger to use: Automatic (SharpDbg when a .NET 11 runtime is installed, otherwise netcoredbg), or always one of them.</summary>
    public Services.Debugging.DebuggerChoice Debugger { get; init; } = Services.Debugging.DebuggerChoice.Automatic;

    // ---- Avalonia tools

    /// <summary>The Resources panel (View &gt; Resources): the project's x:Keys with swatches and use counts. Off, it's closed and leaves the View menu.</summary>
    public bool ResourceBrowser { get; init; } = true;

    /// <summary>
    /// The Live Visual Tree panel (like Avalonia's DevTools): the running app's controls, read through a hook
    /// loaded into it when it's started from the IDE. Off, nothing is added to a program the IDE runs.
    /// </summary>
    public bool LiveVisualTree { get; init; } = true;

    /// <summary>
    /// XAML hot reload: saving an .axaml file while its app runs from the IDE (Run or Debug)
    /// updates the controls on screen built from it, through the same hook. Off, saving does nothing to the app.
    /// </summary>
    public bool XamlHotReload { get; init; } = true;

    /// <summary>
    /// C# hot reload: a program started with Run in Debug takes saved C# changes (method bodies, added
    /// members) while it runs, through the same hook and Roslyn's Edit and Continue engine. Not under the debugger.
    /// Off, Run starts programs as before.
    /// </summary>
    public bool CSharpHotReload { get; init; } = true;

    // ---- Editing

    /// <summary>
    /// Multiple carets: Alt+click adds one, Add Next Match (Ctrl+D or Shift+Alt+., by keymap) adds the next match of the selection,
    /// Ctrl+Alt+Up/Down add one above or below, and typing goes to all of them. Escape goes back to one.
    /// </summary>
    public bool MultipleCarets { get; init; } = true;

    // ---- Environment

    /// <summary>
    /// At startup, ask NuGet (dotnet new update --check-only) whether the installed project templates (Avalonia's...)
    /// have a newer version, and offer to update them.
    /// </summary>
    public bool CheckTemplateUpdates { get; init; } = true;

    // ---- Claude

    /// <summary>
    /// The Claude panel's conversations can use the IDE's own tools (render_xaml, get_problems...: Services/Mcp). Off,
    /// their calls are turned away straight away, in a conversation that's going on too. Claude Code in a terminal
    /// isn't affected (it's set up there, with claude mcp).
    /// </summary>
    public bool ClaudeIdeTools { get; init; } = true;
}

/// <summary>Settings > Navigation > Navigation bar: what the bar above the editor shows.</summary>
public enum NavigationBarStyle
{
    /// <summary>No bar (AXAML files keep theirs for the preview buttons).</summary>
    Off,
    /// <summary>Project | Type | Member drop-downs (AXAML: Project | Element).</summary>
    DropDowns,
    /// <summary>The path to the caret: Namespace › Type › Member (AXAML: the element path), each part a drop-down of its neighbours.</summary>
    Breadcrumbs
}
