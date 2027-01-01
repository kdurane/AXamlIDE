using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AXamlIDE.Models;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Publishing;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Services.Dialogs;

/// <summary>
/// Everything that opens a window or a picker on the user's behalf. View models and editor
/// controllers depend on this instead of being handed the Window, so they have no UI types in
/// them and can be tested with a fake.
/// </summary>
public interface IDialogService
{
    // Prompts
    Task<SaveChoice> AskSaveAsync(OpenDocument doc);
    /// <summary>One question for several unsaved documents (listed); the answer is for all.</summary>
    Task<SaveChoice> AskSaveAsync(IReadOnlyList<OpenDocument> documents);
    /// <summary>A one-line text box; null if cancelled.</summary>
    Task<string?> PromptForTextAsync(string title, string placeholder, string acceptText = "OK", string initialText = "");

    /// <summary>A message with one OK button (Help > About).</summary>
    Task ShowMessageAsync(string title, string message);

    /// <summary>A yes/no question; true if the user chose <paramref name="confirmText"/>.</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText);
    /// <summary>A question with a button per choice, then Cancel: the choice clicked, or null.</summary>
    Task<string?> ChooseAsync(string title, string message, IReadOnlyList<string> choices);
    /// <summary>
    /// A warning before something that can't be undone, with a warning sign, the <paramref name="files"/> it touches
    /// listed, a button per choice and Cancel (the default): the choice clicked, or null for Cancel.
    /// </summary>
    Task<string?> WarnAsync(string title, string message, IReadOnlyList<string> choices, IReadOnlyList<string>? files = null);

    /// <summary>
    /// "Move X to B?", with an "update namespaces and references" check box (ticked) when
    /// <paramref name="offerNamespaceUpdate"/>. Enter moves, Esc cancels.
    /// </summary>
    Task<MoveChoice> ConfirmMoveAsync(string message, bool offerNamespaceUpdate);

    /// <summary>
    /// "Apply the rename in N files?"; with <paramref name="fileRename"/> (the type's file, "Foo.cs to Bar.cs"), a
    /// ticked check box to rename the file too.
    /// </summary>
    Task<RenameChoice> ConfirmRenameAsync(IReadOnlyDictionary<string, List<(LspRange Range, string NewText)>> changes, string? fileRename = null);
    Task<bool> ConfirmWorkspaceReplaceAsync(WorkspaceReplacePlan plan);

    // Pickers
    Task<string?> ShowQuickOpenDialogAsync(IReadOnlyList<string> files);
    Task<LspLocation?> PickLocationAsync(string title, IReadOnlyList<LspLocation> locations, Func<LspLocation, string> display);
    /// <summary>Pick one of <paramref name="items"/>; null if cancelled.</summary>
    Task<string?> PickAsync(string title, string prompt, IReadOnlyList<string> items);
    Task<string?> PickFolderAsync();
    /// <summary>A .sln, .slnx or .csproj file (Open Project/Solution).</summary>
    Task<string?> PickSolutionOrProjectAsync();
    /// <summary>Pick any number of files (the Claude panel's Add Files); empty if cancelled.</summary>
    Task<IReadOnlyList<string>> PickFilesAsync(string title, string? startFolder = null);
    /// <summary>Save As: a file name to write to, starting in the current file's folder; null if cancelled.</summary>
    Task<string?> PickSaveFileAsync(string currentPath);

    /// <summary>Open Containing Folder: the system file manager on the file's folder (selecting the file where it can).</summary>
    Task OpenContainingFolderAsync(string path);

    /// <summary>Opens a web page in the system browser.</summary>
    Task OpenUrlAsync(string url);

    // Windows
    /// <summary>Settings, at the page (a tab's header) and with the check box of that text focused, when given.</summary>
    Task ShowSettingsAsync(string? page = null, string? option = null);

    /// <summary>The start window over the main window (File > Start Window); it closes when something is chosen.</summary>
    Task ShowStartWindowAsync(ViewModels.StartViewModel start);

    /// <summary>"Clone a repository", starting in <paramref name="defaultLocation"/>: the cloned folder, or null if cancelled.</summary>
    Task<string?> CloneRepositoryAsync(string defaultLocation);

    /// <summary>Show the Android Emulators window (not modal), or bring it to the front if it's open.</summary>
    void ShowAndroidEmulators(ViewModels.AndroidEmulatorsViewModel viewModel);

    /// <summary>The New Emulator window, over the Android Emulators window; the created AVD's name, or null.</summary>
    Task<string?> NewEmulatorAsync(ViewModels.NewEmulatorViewModel viewModel);

    /// <summary>An emulator's Edit Settings window; true when it saved.</summary>
    Task<bool> EditEmulatorSettingsAsync(ViewModels.EmulatorSettingsViewModel viewModel);

    /// <summary>"Create a new project", starting in <paramref name="defaultLocation"/>: the new solution, or null if cancelled.</summary>
    Task<string?> NewProjectAsync(string defaultLocation);

    /// <summary>"Add a new project" to <paramref name="solution"/>: the solution's path once added, or null if cancelled.</summary>
    Task<string?> AddNewProjectAsync(string solution);

    /// <summary>Choose project files to add to a solution (Add > Existing Project...), starting in <paramref name="startFolder"/>.</summary>
    Task<IReadOnlyList<string>> PickProjectsAsync(string startFolder);

    /// <summary>
    /// Add New Item for <paramref name="folder"/>, starting on <paramref name="templateName"/>
    /// (else Class): the files to write (checked: valid name, nothing there yet), or null if cancelled.
    /// </summary>
    Task<IReadOnlyList<NewItemFile>?> AddNewItemAsync(string folder, string? workspaceRoot, string? templateName = null);

    /// <summary>The Publish wizard for a new profile: its target and location, or a file to import; null if cancelled.</summary>
    Task<PublishWizardResult?> ShowPublishWizardAsync(string projectPath, IReadOnlyList<string> targetFrameworks);

    /// <summary>Before an Android publish: the version and the key's passwords (checked); null if cancelled.</summary>
    Task<AndroidPublishInput?> AskAndroidPublishAsync(string projectPath, PublishProfile profile);

    /// <summary>Breakpoint Settings, edited in <paramref name="settings"/>: true for OK.</summary>
    Task<bool> EditBreakpointSettingsAsync(ViewModels.BreakpointSettingsViewModel settings);

    /// <summary>Profile settings ("Show all settings"): the edited profile (not yet saved), or null if cancelled.</summary>
    Task<PublishProfile?> EditPublishProfileAsync(string projectPath, PublishProfile profile, IReadOnlyList<string> targetFrameworks);
}
