using AXamlIDE.Editor.Highlighting;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Git;
using AXamlIDE.Services.Languages;
using AXamlIDE.Services.Settings;
using AXamlIDE.Services.Snippets;
using AXamlIDE.Services.Workspace;
using AXamlIDE.Services.Xaml;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.Services.Editor;

/// <summary>Everything an editor pane needs from outside, handed over once in Initialize().</summary>
public sealed record EditorServices(
    IEditorSettings Settings,
    XamlLanguageService Xaml,
    IDocumentHost Documents,
    IDialogService Dialogs,
    IClipboardService Clipboard,
    LanguageSessionService Languages,
    NavigationService Navigation,
    WorkspaceEditService WorkspaceEdits,
    XamlQuickFixService XamlQuickFixes,
    DebugSnapshotTracker DebugSnapshots,
    EditorGrammars Grammars,
    CodeHighlighter CodeHighlighter,
    SnippetLibrary Snippets,
    GitService Git,
    GitStatusTracker GitStatus,
    WorkspaceModel Workspace,
    IMessenger Messenger);
