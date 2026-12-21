using AXamlIDE.Messages;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.Commands;

/// <summary>
/// One command per editor action, for menus and the KeyMap to bind to. Each just sends an
/// <see cref="EditorActionMessage"/>, so callers never need a reference to the editor pane
/// (which matters once panels can live in other windows).
/// </summary>
public sealed class EditorCommands(IMessenger messenger)
{
    public IRelayCommand GoToDefinition { get; } = Make(messenger, EditorAction.GoToDefinition);
    public IRelayCommand FindReferences { get; } = Make(messenger, EditorAction.FindReferences);
    public IRelayCommand GoToImplementation { get; } = Make(messenger, EditorAction.GoToImplementation);
    public IRelayCommand GoToTypeDefinition { get; } = Make(messenger, EditorAction.GoToTypeDefinition);
    /// <summary>Callers and callees of the method at the caret, in the Hierarchy panel.</summary>
    public IRelayCommand CallHierarchy { get; } = Make(messenger, EditorAction.CallHierarchy);
    /// <summary>Base and derived types of the type at the caret, in the Hierarchy panel.</summary>
    public IRelayCommand TypeHierarchy { get; } = Make(messenger, EditorAction.TypeHierarchy);
    public IRelayCommand FormatSelection { get; } = Make(messenger, EditorAction.FormatSelection);
    /// <summary>Grow the selection to the next enclosing piece of syntax (word, expression, statement, block...).</summary>
    public IRelayCommand ExpandSelection { get; } = Make(messenger, EditorAction.ExpandSelection);
    public IRelayCommand ShrinkSelection { get; } = Make(messenger, EditorAction.ShrinkSelection);

    /// <summary>Multiple carets (MultiCaretController): the next copy of the selection, every copy, a line above or below, line ends.</summary>
    public IRelayCommand AddNextMatch { get; } = Make(messenger, EditorAction.AddNextMatch);
    public IRelayCommand SelectAllMatches { get; } = Make(messenger, EditorAction.SelectAllMatches);
    public IRelayCommand AddCaretAbove { get; } = Make(messenger, EditorAction.AddCaretAbove);
    public IRelayCommand AddCaretBelow { get; } = Make(messenger, EditorAction.AddCaretBelow);
    public IRelayCommand AddCaretsToLineEnds { get; } = Make(messenger, EditorAction.AddCaretsToLineEnds);
    public IRelayCommand RenameSymbol { get; } = Make(messenger, EditorAction.RenameSymbol);
    public IRelayCommand QuickOpen { get; } = Make(messenger, EditorAction.QuickOpen);
    public IRelayCommand WorkspaceSymbols { get; } = Make(messenger, EditorAction.WorkspaceSymbols);
    public IRelayCommand QuickActions { get; } = Make(messenger, EditorAction.QuickActions);
    public IRelayCommand SignatureHelp { get; } = Make(messenger, EditorAction.SignatureHelp);
    public IRelayCommand Completion { get; } = Make(messenger, EditorAction.Completion);

    // The editor handles these keys itself (Ctrl+Z, Ctrl+C...); the commands are for the Edit menu.
    public IRelayCommand Undo { get; } = Make(messenger, EditorAction.Undo);
    public IRelayCommand Redo { get; } = Make(messenger, EditorAction.Redo);
    public IRelayCommand Cut { get; } = Make(messenger, EditorAction.Cut);
    public IRelayCommand Copy { get; } = Make(messenger, EditorAction.Copy);
    public IRelayCommand Paste { get; } = Make(messenger, EditorAction.Paste);
    public IRelayCommand SelectAll { get; } = Make(messenger, EditorAction.SelectAll);

    /// <summary>Debug > Add Watch (and the editor's menu while paused): the selection, or the expression at the caret.</summary>
    public IRelayCommand AddWatch { get; } = Make(messenger, EditorAction.AddWatch);
    public IRelayCommand InsertSnippet { get; } = Make(messenger, EditorAction.InsertSnippet);

    /// <summary>Ctrl+/ and Ctrl+K, Ctrl+C / Ctrl+K, Ctrl+U: line comments in C#, whole elements in AXAML.</summary>
    public IRelayCommand ToggleComment { get; } = Make(messenger, EditorAction.ToggleComment);
    public IRelayCommand CommentSelection { get; } = Make(messenger, EditorAction.CommentSelection);
    public IRelayCommand UncommentSelection { get; } = Make(messenger, EditorAction.UncommentSelection);

    /// <summary>Edit > Find / Replace (Ctrl+F, Ctrl+H): the editor's search panel; Go To Line (Ctrl+G).</summary>
    public IRelayCommand Find { get; } = Make(messenger, EditorAction.Find);
    public IRelayCommand Replace { get; } = Make(messenger, EditorAction.Replace);
    public IRelayCommand GoToLine { get; } = Make(messenger, EditorAction.GoToLine);

    /// <summary>Debug > Toggle Breakpoint (F9): on the caret's line.</summary>
    public IRelayCommand ToggleBreakpoint { get; } = Make(messenger, EditorAction.ToggleBreakpoint);

    /// <summary>Git in the editor: step through the changed blocks (showing what each was), put one back.</summary>
    public IRelayCommand NextChange { get; } = Make(messenger, EditorAction.NextChange);
    public IRelayCommand PreviousChange { get; } = Make(messenger, EditorAction.PreviousChange);
    public IRelayCommand RevertChange { get; } = Make(messenger, EditorAction.RevertChange);

    /// <summary>A merge conflict at the caret: keep one side, or both (the inline merge actions).</summary>
    public IRelayCommand AcceptCurrentChange { get; } = Make(messenger, EditorAction.AcceptCurrentChange);
    public IRelayCommand AcceptIncomingChange { get; } = Make(messenger, EditorAction.AcceptIncomingChange);
    public IRelayCommand AcceptBothChanges { get; } = Make(messenger, EditorAction.AcceptBothChanges);

    /// <summary>Line commands (Core LineEdits) on the selected lines or the caret's line.</summary>
    public IRelayCommand MoveLinesUp { get; } = Make(messenger, EditorAction.MoveLinesUp);
    public IRelayCommand MoveLinesDown { get; } = Make(messenger, EditorAction.MoveLinesDown);
    public IRelayCommand DuplicateLines { get; } = Make(messenger, EditorAction.DuplicateLines);
    public IRelayCommand DeleteLines { get; } = Make(messenger, EditorAction.DeleteLines);
    public IRelayCommand JoinLines { get; } = Make(messenger, EditorAction.JoinLines);
    public IRelayCommand MakeUppercase { get; } = Make(messenger, EditorAction.MakeUppercase);
    public IRelayCommand MakeLowercase { get; } = Make(messenger, EditorAction.MakeLowercase);

    private static RelayCommand Make(IMessenger messenger, EditorAction action)
        => new(() => messenger.Send(new EditorActionMessage(action)));
}
