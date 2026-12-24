using System.Collections.Generic;
using System.Linq;

namespace AXamlIDE.Services.Keymaps;

/// <summary>Where a shortcut works.</summary>
public enum CommandScope
{
    /// <summary>Anywhere in the IDE's windows.</summary>
    Global,

    /// <summary>Only while the text editor has the keyboard focus (so F2 in the explorer still renames the file).</summary>
    TextEditor
}

/// <summary>
/// A command a keymap can give a shortcut to. <see cref="Id"/> is what keymap files use, named like Visual
/// Studio's (Category.Command), so it never changes even when the menu text does.
/// </summary>
public sealed record IdeCommandInfo(string Id, string Name, string Description, CommandScope Scope = CommandScope.Global)
{
    /// <summary>The part before the dot: "Edit" for Edit.ToggleComment.</summary>
    public string Category => Id[..Id.IndexOf('.')];
}

/// <summary>
/// Every command that can have a shortcut, with the short description the Settings > Keyboard page shows.
/// To add one: add it here, wire its id to a command in Shell/KeyMap.cs, and give it keys in the keymap files
/// (Services/Keymaps/*.json). The app refuses to start if KeyMap and this list disagree.
/// </summary>
public static class CommandCatalog
{
    private const CommandScope Editor = CommandScope.TextEditor;

    public static IReadOnlyList<IdeCommandInfo> All { get; } =
    [
        // ---- File
        new("File.OpenFolder", "Open Folder", "Open a folder as the workspace."),
        new("File.OpenSolution", "Open Project/Solution", "Open a .sln or .slnx solution, or a .csproj project on its own."),
        new("File.NewProject", "New Project", "Create a new project and solution from a template."),
        new("File.CloneRepository", "Clone Repository", "Clone a Git repository and open it."),
        new("File.StartWindow", "Start Window", "Show the start window: recent solutions and folders, clone, open or create."),
        new("File.Save", "Save", "Save the current document."),
        new("File.SaveAs", "Save As", "Save the current document under another name."),
        new("File.ChangeEncoding", "Change File Encoding", "Reopen the current document as another encoding (when it shows \"\uFFFD\"), or save it in one."),
        new("File.SaveAll", "Save All", "Save every document with unsaved changes."),
        new("File.Close", "Close Tab", "Close the current document."),
        new("File.CloseAll", "Close All Documents", "Close every document tab, asking about unsaved changes."),
        new("File.CloseAllButPinned", "Close All But Pinned", "Close every document tab that isn't pinned."),
        new("File.PinTab", "Pin Tab", "Pin the current tab (or unpin it): Close All But This / But Pinned keep it open."),
        new("File.NewItem", "New Item", "Add a new file from a template to the folder selected in the explorer."),
        new("File.NewClass", "New Class", "Add a new C# class to the folder selected in the explorer."),
        new("File.NewFolder", "New Folder", "Add a new folder to the folder selected in the explorer."),
        new("File.AddNewProject", "Add New Project", "Make a project from a template and add it to the open solution."),
        new("File.AddExistingProject", "Add Existing Project", "Add project files from disk to the open solution."),

        // ---- Edit
        new("Edit.ToggleComment", "Toggle Comment", "Comment out the selected lines, or uncomment them if they're already comments. In AXAML, whole elements.", Editor),
        new("Edit.CommentSelection", "Comment Selection", "Comment out the selected lines. In AXAML, whole elements.", Editor),
        new("Edit.UncommentSelection", "Uncomment Selection", "Remove the comment markers from the selected lines.", Editor),
        new("Edit.FormatDocument", "Format Document", "Reformat the current document."),
        new("Edit.FormatSelection", "Format Selection", "Reformat the selected lines (or the caret's line) in C#.", Editor),
        new("Edit.ExpandSelection", "Expand Selection", "Grow the selection to the next enclosing piece of C#: word, expression, statement, block, member.", Editor),
        new("Edit.AddNextMatch", "Add Next Match", "Select the next copy of the selected text with a caret of its own (with nothing selected, select the word first). Type to change them all.", Editor),
        new("Edit.SelectAllMatches", "Select All Matches", "Put a caret on every copy of the selected text (or of the word at the caret).", Editor),
        new("Edit.AddCaretAbove", "Add Caret Above", "Add a caret on the line above, in the same column.", Editor),
        new("Edit.AddCaretBelow", "Add Caret Below", "Add a caret on the line below, in the same column.", Editor),
        new("Edit.AddCaretsToLineEnds", "Add Carets to Line Ends", "Put a caret at the end of every selected line.", Editor),
        new("Edit.ShrinkSelection", "Shrink Selection", "Take the selection back one step after Expand Selection.", Editor),
        new("Edit.MoveLinesUp", "Move Lines Up", "Move the selected lines (or the caret's line) up one line.", Editor),
        new("Edit.MoveLinesDown", "Move Lines Down", "Move the selected lines (or the caret's line) down one line.", Editor),
        new("Edit.DuplicateLines", "Duplicate", "Copy the caret's line (or the selected lines) below itself; a selection inside one line is copied straight after it.", Editor),
        new("Edit.DeleteLines", "Delete Lines", "Delete the selected lines, or the caret's line.", Editor),
        new("Edit.JoinLines", "Join Lines", "Join the selected lines into one, or the caret's line with the next.", Editor),
        new("Edit.MakeUppercase", "Make Uppercase", "Upper-case the selection, or the word at the caret.", Editor),
        new("Edit.MakeLowercase", "Make Lowercase", "Lower-case the selection, or the word at the caret.", Editor),
        new("Edit.ToggleBookmark", "Toggle Bookmark", "Bookmark the caret's line, or take its bookmark off."),
        new("Edit.NextBookmark", "Next Bookmark", "Go to the next bookmark, through the open documents."),
        new("Edit.PreviousBookmark", "Previous Bookmark", "Go to the previous bookmark, through the open documents."),
        new("Edit.ClearBookmarks", "Clear Bookmarks", "Remove every bookmark in the open documents."),
        new("Edit.Find", "Find", "Find text in the current document."),
        new("Edit.Replace", "Replace", "Find and replace text in the current document."),
        new("Edit.GoToLine", "Go To Line", "Go to a line number in the current document."),
        new("Edit.FindInFiles", "Find in Files", "Search every file in the workspace."),
        new("Edit.Rename", "Rename Symbol", "Rename the C# symbol at the caret and every reference to it.", Editor),
        new("Edit.QuickActions", "Quick Actions", "Show the fixes and refactorings for the caret (the light bulb).", Editor),
        new("Edit.CompleteWord", "Complete Word", "Show the completion list.", Editor),
        new("Edit.ParameterInfo", "Parameter Info", "Show the parameters of the method being called.", Editor),
        new("Edit.InsertSnippet", "Insert Snippet", "Pick a code snippet to insert at the caret.", Editor),

        // ---- View
        new("View.ToggleSideBar", "Show/Hide Side Bar", "Show or hide the side bar."),
        new("View.SplitEditorDown", "Split Down", "Show the file twice in its tab, a second view below the first, to see two parts of it at once."),
        new("View.SplitEditorRight", "Split Right", "Show the file twice in its tab, a second view to the right of the first."),
        new("View.RemoveSplit", "Remove Split", "Show the file once again in its tab (the view you were last in stays)."),
        new("View.WordWrap", "Word Wrap", "Wrap long lines at the editor's edge instead of scrolling sideways."),
        new("View.SortNavigationBar", "Sort Navigation Bar A–Z", "List the navigation bar's types and members A–Z, or in the order they are in the file."),
        new("View.ShowWhitespace", "Show Whitespace", "Show spaces, tabs and line ends as faint marks."),
        new("View.StandardToolbar", "Standard Toolbar", "Show or hide the Standard toolbar: back/forward, save, undo/redo."),
        new("View.TextEditorToolbar", "Text Editor Toolbar", "Show or hide the Text Editor toolbar: comments, bookmarks, line commands, word wrap."),
        new("View.Explorer", "Explorer", "Show the Explorer."),
        new("View.Git", "Git", "Show the Git panel."),
        new("View.RunAndDebug", "Run and Debug", "Show the side bar's Debug tab: diagnostics, variables, watches and the call stack."),
        new("View.GitGraph", "Git Graph", "Show the Git panel's graph of commits and branches."),
        new("View.Properties", "Properties", "Show the properties of the item selected in the explorer."),
        new("View.Problems", "Problems", "Show the Problems list."),
        new("View.Output", "Output", "Show the Output panel."),
        new("View.DebugConsole", "Debug Console", "Show the Debug Console."),
        new("View.Terminal", "Terminal", "Show the Terminal and type a command."),
        new("View.TestExplorer", "Test Explorer", "Show the Tests panel."),
        new("View.LiveVisualTree", "Live Visual Tree", "Show the Live Visual Tree: the controls of the Avalonia app you ran from the IDE, with their properties."),
        new("View.Resources", "Resources", "Show the Resources panel: the project's x:Key resources, with swatches and uses."),
        new("View.TogglePanel", "Show/Hide Panel", "Show or hide the bottom panel (Problems, Output, Terminal...)."),
        new("View.ResetWindowLayout", "Reset Window Layout", "Put every panel back where it started, at its first size, and floating tabs back in the main window."),
        new("View.Claude", "Claude", "Open the Claude tab and type a message."),
        new("View.SelectInPreview", "Select Element in Preview", "Turn the AXAML preview's select mode on or off: clicking a control in the preview goes to its XAML (Ctrl+click always does)."),
        new("View.RestartPreview", "Restart Preview", "Start the AXAML preview's designer host again, for when it crashed or stopped updating."),

        // ---- Claude
        new("Claude.NewChat", "New Claude Chat", "Start a new conversation in the Claude tab."),

        // ---- Git
        new("Git.GenerateCommitMessage", "Generate Commit Message", "Have Claude write the commit message for the changes about to be committed."),
        new("Git.Pull", "Git: Pull", "Pull the current branch from its remote."),
        new("Git.Push", "Git: Push", "Push the current branch (publishing it if it isn't on a remote yet)."),
        new("Git.Fetch", "Git: Fetch", "Fetch every remote's branches."),
        new("Git.Sync", "Git: Sync", "Pull, then push the current branch."),
        new("Git.UndoLastCommit", "Git: Undo Last Commit", "Take back the last commit, keeping its changes staged."),
        new("Git.DiscardAll", "Git: Discard All Changes", "Put every changed file back as in the last commit (asks first)."),
        new("Git.NewBranch", "Git: New Branch", "Create a branch and switch to it."),
        new("Git.SwitchBranch", "Git: Switch Branch", "Check out another branch."),
        new("Git.MergeBranch", "Git: Merge Branch", "Merge another branch into the current one."),
        new("Git.Stash", "Git: Stash Changes", "Put every change aside, new files too."),
        new("Git.NextChange", "Git: Next Change", "Go to the next changed block in the file and show what it was.", Editor),
        new("Git.PreviousChange", "Git: Previous Change", "Go to the previous changed block in the file and show what it was.", Editor),
        new("Git.RevertChange", "Git: Revert Change", "Put the changed block at the caret back as it is in git (Ctrl+Z undoes it).", Editor),
        new("Git.AcceptCurrentChange", "Git: Accept Current Change", "In the merge conflict at the caret, keep the current side (ours).", Editor),
        new("Git.AcceptIncomingChange", "Git: Accept Incoming Change", "In the merge conflict at the caret, keep the incoming side (theirs).", Editor),
        new("Git.AcceptBothChanges", "Git: Accept Both Changes", "In the merge conflict at the caret, keep both sides, current first.", Editor),

        // ---- Navigate
        new("Navigate.SearchEverywhere", "Search Everywhere", "Find types, files, symbols, actions and options by name (also double Shift)."),
        new("Navigate.FindAction", "Find Action", "Find an IDE command or option by name and run it."),
        new("Navigate.GoToFile", "Go to File", "Find a file by name and open it."),
        new("Navigate.GoToSymbol", "Go to Symbol", "Find a type or member anywhere in the workspace."),
        new("Navigate.GoToDefinition", "Go to Definition", "Jump to where the symbol at the caret is declared.", Editor),
        new("Navigate.FindAllReferences", "Find All References", "List every use of the symbol at the caret.", Editor),
        new("Navigate.GoToImplementation", "Go to Implementation", "Jump to what implements or overrides the interface, abstract member or type at the caret.", Editor),
        new("Navigate.GoToTypeDefinition", "Go to Type Definition", "Jump to the declaration of the type of the variable, parameter or member at the caret.", Editor),
        new("Navigate.CallHierarchy", "View Call Hierarchy", "Show who calls the method at the caret, and what it calls, as a tree.", Editor),
        new("Navigate.TypeHierarchy", "View Type Hierarchy", "Show the base types and derived types of the type at the caret, as a tree.", Editor),
        new("Navigate.Back", "Navigate Backward", "Go back to where you were before the last jump or tab switch."),
        new("Navigate.Forward", "Navigate Forward", "Go forward again after Navigate Backward."),
        new("Navigate.NextProblem", "Next Problem", "Go to the next error or warning."),
        new("Navigate.PreviousProblem", "Previous Problem", "Go to the previous error or warning."),

        // ---- Build (the startup project)
        new("Build.Build", "Build", "Build the startup project."),
        new("Build.Rebuild", "Rebuild", "Clean, then build the startup project."),
        new("Build.Clean", "Clean", "Delete the startup project's build output."),
        new("Build.Publish", "Publish", "Publish the selected project."),

        // ---- Debug
        new("Debug.StartOrContinue", "Start Debugging / Continue", "Start the startup project under the debugger, or continue when paused."),
        new("Debug.StartWithoutDebugging", "Start Without Debugging", "Run the startup project without the debugger."),
        new("Debug.Stop", "Stop", "Stop the running project."),
        new("Debug.Restart", "Restart", "Stop and start debugging again."),
        new("Debug.Pause", "Pause", "Pause the program being debugged."),
        new("Debug.StepOver", "Step Over", "Run the current line and stop at the next one."),
        new("Debug.StepInto", "Step Into", "Step into the call on the current line."),
        new("Debug.StepOut", "Step Out", "Run to the end of the current method."),
        new("Debug.RunToCursor", "Run to Cursor", "Go on (or start debugging) and stop at the caret's line."),
        new("Debug.ForceRunToCursor", "Force Run to Cursor", "Run to the caret's line without stopping at breakpoints on the way."),
        new("Debug.HotReload", "Hot Reload", "Send the active file's changes to the app running from the IDE without saving (saving does it too): .axaml in Run or Debug, .cs in Run."),
        new("Debug.SetNextStatement", "Set Next Statement", "While paused, make the caret's line the next to run (in the same method), without running anything in between."),
        new("Debug.ToggleBreakpoint", "Toggle Breakpoint", "Set or remove a breakpoint on the caret's line.", Editor),
        new("Debug.DeleteAllBreakpoints", "Delete All Breakpoints", "Remove every breakpoint, in open and closed files."),
        new("Debug.AddWatch", "Add Watch", "Watch the selection, or the expression at the caret.", Editor),
        new("Debug.Watch", "Watch Window", "Show the Debug tab's Watch section."),
        new("Debug.Locals", "Locals Window", "Show the Debug tab's Variables section."),
        new("Debug.CallStack", "Call Stack Window", "Show the Debug tab's Call Stack section."),
        new("Debug.Breakpoints", "Breakpoints Window", "Show the Debug tab's Breakpoints section."),
        new("Debug.DiagnosticTools", "Diagnostic Tools", "Show the Debug tab's memory and CPU graphs."),

        // ---- Test
        new("Test.RunAll", "Run All Tests", "Run every test in the workspace's test projects."),
        new("Test.RunFailed", "Run Failed Tests", "Run the tests that failed last time."),
        new("Test.DebugSelected", "Debug Selected Tests", "Run the test, class or project selected in Test Explorer under the debugger: it stops at breakpoints."),

        // ---- Analyze menu
        new("Analyze.RunCodeAnalysisOnSolution", "Run Code Analysis on Solution", "Run every analyzer (IDE0005, CA1822...) over every file in the solution, once, and list what they find in Problems."),

        // ---- Tools
        new("Tools.SolutionWideAnalysis", "Solution-Wide Analysis", "Turn checking every file in the solution (not just the open ones) for compiler errors as you type on or off."),
        new("Tools.CheckTemplateUpdates", "Check for Template Updates", "Ask NuGet whether the installed dotnet new templates (Avalonia's...) have a newer version, and offer to update them."),
        new("Tools.AndroidEmulators", "Android Emulators", "Show the Android emulators on this machine: start, close, cold boot or wipe them."),
        new("Tools.Settings", "Settings", "Open the settings window."),
    ];

    private static readonly Dictionary<string, IdeCommandInfo> ById = All.ToDictionary(c => c.Id);

    public static IdeCommandInfo? Find(string id) => ById.GetValueOrDefault(id);
}
