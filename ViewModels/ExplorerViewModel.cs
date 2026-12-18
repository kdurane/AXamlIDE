using System;
using System.IO;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Editor;
using AXamlIDE.Services.Languages;
using AXamlIDE.Services.Settings;
using AXamlIDE.Services.Workspace;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using AXamlIDE.Shell;

namespace AXamlIDE.ViewModels;

/// <summary>
/// The Explorer panel: the workspace tree plus what you can do to a node (open, refresh, build,
/// run, debug; cut/copy/paste, rename and delete are in ExplorerViewModel.Files.cs).
/// The workspace itself (open/close, selection) is <see cref="WorkspaceViewModel"/>.
/// Like Visual Studio's Solution Explorer, it can follow the document being edited (Track Active Item, a setting).
/// </summary>
public sealed partial class ExplorerViewModel
{
    private readonly WorkspaceModel _model;
    private readonly IDocumentHost _documents;
    private readonly DocumentManager _openDocuments;
    private readonly TerminalViewModel _terminal;
    private readonly IDialogService _dialogs;
    private readonly IMessenger _messenger;
    private readonly ImageViewerManager _images;
    private readonly LanguageSessionService _languages;
    private readonly WorkspaceEditService _edits;

    public ExplorerViewModel(
        WorkspaceViewModel workspace,
        WorkspaceModel model,
        RunViewModel run,
        GitViewModel git,
        PropertiesViewModel properties,
        NuGetManager nuget,
        SolutionConverter converter,
        PublishManager publish,
        TerminalViewModel terminal,
        IDocumentHost documents,
        DocumentManager openDocuments,
        IDialogService dialogs,
        IMessenger messenger,
        ImageViewerManager images,
        IEditorSettings settings,
        LanguageSessionService languages,
        WorkspaceEditService edits)
    {
        Workspace = workspace;
        _model = model;
        Run = run;
        Git = git;
        Properties = properties;
        NuGet = nuget;
        Converter = converter;
        Publish = publish;
        _terminal = terminal;
        _documents = documents;
        _openDocuments = openDocuments;
        _dialogs = dialogs;
        _messenger = messenger;
        _images = images;
        _languages = languages;
        _edits = edits;

        // The editor's Rename renamed a type, and the file named after it follows.
        messenger.Register<ExplorerViewModel, RenameFileMessage>(this, (explorer, message) => explorer.RenameFileAsync(message.Path, message.NewName).Forget());

        // Add > New/Existing Project need a solution to add to.
        workspace.Opened += NotifySolutionCommands;
        workspace.Closed += NotifySolutionCommands;

        openDocuments.ActiveChanged += document =>
        {
            if (settings.Features.TrackActiveItem)
                TrackActiveAsync(document).Forget();
        };
    }

    public WorkspaceViewModel Workspace { get; }

    /// <summary>The Git commands for a node's file or folder (the explorer's Git submenu).</summary>
    public GitViewModel Git { get; }

    /// <summary>Right-click > Properties: the panel under the explorer, following the selection.</summary>
    public PropertiesViewModel Properties { get; }

    /// <summary>Right-click a project > Manage NuGet Packages...</summary>
    public NuGetManager NuGet { get; }

    /// <summary>Right-click the solution > Convert to .slnx (also on the File menu).</summary>
    public SolutionConverter Converter { get; }

    /// <summary>Right-click a project > Publish...</summary>
    public PublishManager Publish { get; }

    /// <summary>Build / Run / Start Debugging for a node (the node is the command parameter).</summary>
    public RunViewModel Run { get; }

    [RelayCommand]
    private void OpenFile(ProjectTreeNode? node)
    {
        if (node is not { Kind: NodeKind.File } || string.IsNullOrEmpty(node.FullPath))
            return;
        try
        {
            if (!_images.TryOpen(node.FullPath))
                _documents.OpenAndActivate(node.FullPath);

        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Status($"Couldn't open '{node.FullPath}': {ex.Message}");
        }
    }

    /// <summary>
    /// Right-click a project > Open Project File, or the solution > Open Solution File: the .csproj or .sln/.slnx behind
    /// the node, in the editor (also how an unloaded project gets edited, as in Visual Studio).
    /// </summary>
    [RelayCommand]
    private void OpenProjectFile(ProjectTreeNode? node)
    {
        if (node is not { Kind: NodeKind.Project or NodeKind.Solution } || string.IsNullOrEmpty(node.FullPath))
            return;
        try
        {
            _documents.OpenAndActivate(node.FullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Status($"Couldn't open '{node.FullPath}': {ex.Message}");
        }
    }

    private void NotifySolutionCommands()
    {
        AddNewProjectCommand.NotifyCanExecuteChanged();
        AddExistingProjectCommand.NotifyCanExecuteChanged();
    }

    private bool HasSolution(ProjectTreeNode? node) => Workspace.SolutionPath is not null;

    /// <summary>
    /// Right-click the solution > Add > New Project... (also File > Add): Visual Studio's "Add a new project", a project
    /// from a template, made in the solution's folder (or where chosen) and added to the solution.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSolution))]
    private async Task AddNewProject(ProjectTreeNode? node)
    {
        if (Workspace.SolutionPath is not { } solution)
            return;
        if (await _dialogs.AddNewProjectAsync(solution) is not null)
            await Workspace.ReloadSolutionAsync();
    }

    /// <summary>Right-click the solution > Add > Existing Project... (also File > Add): project files picked on disk, added to the solution.</summary>
    [RelayCommand(CanExecute = nameof(HasSolution))]
    private async Task AddExistingProject(ProjectTreeNode? node)
    {
        if (Workspace.SolutionPath is not { } solution)
            return;
        var projects = await _dialogs.PickProjectsAsync(Path.GetDirectoryName(solution)!);
        if (projects.Count > 0)
            await Workspace.AddProjectsAsync(projects);
    }

    /// <summary>Right-click a solution's project > Unload Project.</summary>
    [RelayCommand]
    private Task UnloadProject(ProjectTreeNode? node) => node is null ? Task.CompletedTask : Workspace.UnloadProjectAsync(node);

    /// <summary>
    /// Right-click a solution's project > Remove (or Delete on it), as in Visual Studio: out of the solution file after
    /// asking, files left on disk.
    /// </summary>
    [RelayCommand]
    private async Task RemoveProject(ProjectTreeNode? node)
    {
        if (node is null || !Workspace.IsSolutionProject(node) || Workspace.SolutionPath is not { } solution)
            return;
        if (!await _dialogs.ConfirmAsync("Remove Project",
                $"Remove {node.Name} from {Path.GetFileName(solution)}? Its files stay on disk.",
                "Remove"))
            return;
        await Workspace.RemoveProjectAsync(node);
    }

    /// <summary>Right-click an unloaded project > Reload Project.</summary>
    [RelayCommand]
    private Task ReloadProject(ProjectTreeNode? node) => node is null ? Task.CompletedTask : Workspace.ReloadProjectAsync(node);

    /// <summary>Visual Studio's Open Containing Folder: the system file manager on the node's folder.</summary>
    [RelayCommand]
    private async Task OpenContainingFolder(ProjectTreeNode? node)
    {
        if (node is null || string.IsNullOrEmpty(node.FullPath))
            return;
        try
        {
            await _dialogs.OpenContainingFolderAsync(node.FullPath);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Status($"Couldn't open the folder: {ex.Message}");
        }
    }

    /// <summary>Visual Studio's Open in Terminal: the Terminal panel, with a shell in the node's folder.</summary>
    [RelayCommand]
    private void OpenInTerminal(ProjectTreeNode? node)
    {
        if (node is null || FolderFor(node) is not { } folder || !Directory.Exists(folder))
            return;
        _terminal.StartIn(folder);
        _messenger.Send(new ShowToolTabMessage(ToolTab.Terminal));
        _terminal.RequestFocus();
    }

    [RelayCommand]
    private async Task RefreshAsync(ProjectTreeNode? node)
    {
        if (node is null)
            return;
        try
        {
            await Workspace.RefreshAsync(node);
        }
        catch (Exception ex)
        {
            Status($"Couldn't refresh '{node.Name}': {ex.Message}");
        }
    }

    /// <summary>The header's Collapse All.</summary>
    [RelayCommand]
    private void CollapseAll() => Workspace.CollapseAll();

    /// <summary>The header's Sync with Active Document: select the open document's file in the tree.</summary>
    [RelayCommand]
    private Task SyncWithActiveDocument() => TrackActiveAsync(_openDocuments.Active);

    /// <summary>Track Active Item: the selected tab's file is selected in the tree (folders opened as needed).</summary>
    private async Task TrackActiveAsync(OpenDocument? document)
    {
        if (document is null || document.IsReadOnly || !Workspace.IsOpen)
            return;
        try
        {
            if (await Workspace.FindOrLoadAsync(document.Path) is { } node && ReferenceEquals(_openDocuments.Active, document))
                Workspace.SelectedNode = node;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a folder that can't be read: the tree just doesn't follow this one
        }
    }

    public void Status(string text) => _messenger.Send(new StatusMessage(text));
}
