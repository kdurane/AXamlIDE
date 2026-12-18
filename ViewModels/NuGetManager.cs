using System;
using System.IO;
using System.Linq;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.NuGet;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Opens the NuGet manager tab (NuGetDockable) for a project (the explorer's "Manage NuGet Packages..." and the
/// Tools menu's), or for the whole solution ("Manage NuGet Packages for Solution...", on the Tools menu and the
/// solution's right-click menu). One tab per project, one for the solution; asking again brings it back.
/// </summary>
public sealed partial class NuGetManager(
    NuGetService nuget,
    DockLayoutViewModel docking,
    WorkspaceViewModel explorer,
    RunViewModel run,
    WorkspaceModel workspace,
    IMessenger messenger)
{
    /// <summary>A project node (a solution's project, or a .csproj file in an opened folder).</summary>
    [RelayCommand]
    private void ManagePackages(ProjectTreeNode? node)
    {
        if (node is not null && IsProject(node))
            Open(node.FullPath);
    }

    /// <summary>Tools > Manage NuGet Packages: the explorer selection's project, else the startup project.</summary>
    [RelayCommand]
    private void ManagePackagesForCurrentProject()
    {
        if ((explorer.SelectedProjectPath() ?? run.StartupProjectPath) is { } path)
            Open(path);
        else
            messenger.Send(new StatusMessage("Select a project in the explorer (or choose a startup project) to manage its NuGet packages."));
    }

    /// <summary>
    /// Tools > Manage NuGet Packages for Solution, and the solution's right-click menu: every loaded project of the
    /// solution (or, for an opened folder, the projects in it).
    /// </summary>
    [RelayCommand]
    private void ManageSolutionPackages()
    {
        var projects = workspace.Projects.Where(project => !workspace.UnloadedProjects.Contains(project) && File.Exists(project)).ToList();
        if (workspace.RootPath is not { } root || projects.Count == 0)
        {
            messenger.Send(new StatusMessage("Open a solution (or a folder with projects) to manage its NuGet packages."));
            return;
        }

        if (!docking.ShowPage(NuGetDockable.SolutionId))
            docking.OpenPage(NuGetDockable.ForSolution(root, projects, nuget, messenger));
    }

    private void Open(string projectPath)
    {
        if (!docking.ShowPage(NuGetDockable.IdFor(projectPath)))
            docking.OpenPage(new NuGetDockable(projectPath, nuget, messenger));
    }

    public static bool IsProject(ProjectTreeNode node)
        => node.Kind == NodeKind.Project
           || node.Kind == NodeKind.File && FileKinds.IsProject(node.FullPath);
}
