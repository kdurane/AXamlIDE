namespace AXamlIDE.Messages;

/// <summary>The editor actions that can be triggered from outside the editor (menus, key bindings).</summary>
public enum EditorAction
{
    GoToDefinition,
    FindReferences,
    GoToImplementation,
    GoToTypeDefinition,
    CallHierarchy,
    TypeHierarchy,
    FormatSelection,
    ExpandSelection,
    ShrinkSelection,
    AddNextMatch,
    SelectAllMatches,
    AddCaretAbove,
    AddCaretBelow,
    AddCaretsToLineEnds,
    RenameSymbol,
    QuickOpen,
    WorkspaceSymbols,
    QuickActions,
    SignatureHelp,
    Completion,
    Undo,
    Redo,
    Cut,
    Copy,
    Paste,
    SelectAll,
    AddWatch,
    InsertSnippet,
    ToggleComment,
    CommentSelection,
    UncommentSelection,
    Find,
    Replace,
    GoToLine,
    ToggleBreakpoint,
    NextChange,
    PreviousChange,
    RevertChange,
    AcceptCurrentChange,
    AcceptIncomingChange,
    AcceptBothChanges
}

/// <summary>Ask the editor pane to perform an action on the active document. Handled by EditorPaneView.</summary>
public sealed record EditorActionMessage(EditorAction Action);
