using System;
using System.IO;
using AXamlIDE.Models;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.ViewModels;

/// <summary>
/// What the explorer's right-click menu (ExplorerView.axaml) shows for one node: which items are visible, and
/// the commands with their parameter. Made fresh each time the menu opens, for the node that was clicked.
/// </summary>
public sealed class ExplorerNodeMenu
{
    public ExplorerNodeMenu(ProjectTreeNode node, ExplorerViewModel explorer)
    {
        Node = node;
        Explorer = explorer;

        IsFile = node.Kind == NodeKind.File;
        CanChange = explorer.CanChange(node);
        HasPath = !string.IsNullOrEmpty(node.FullPath);
        IsUnloaded = node.IsUnloaded;
        CanAdd = HasPath && !IsUnloaded && node.Kind is NodeKind.Directory or NodeKind.Folder or NodeKind.Project or NodeKind.Solution or NodeKind.SolutionItems or NodeKind.File;
        CanRefresh = !IsUnloaded && node.Kind is NodeKind.Directory or NodeKind.Solution or NodeKind.SolutionItems or NodeKind.Project or NodeKind.Folder;
        // A project node in a solution; in an opened folder, projects are plain .csproj files.
        IsProject = !IsUnloaded && NuGetManager.IsProject(node);
        CanBuild = IsProject
                   || IsFile && FileKinds.IsCSharp(node.FullPath);

        // Git acts on the file or folder; a project acts on its folder.
        GitPath = node.Kind switch
        {
            NodeKind.File or NodeKind.Directory or NodeKind.Folder => node.FullPath,
            NodeKind.Project => Path.GetDirectoryName(node.FullPath) ?? "",
            _ => ""
        };
        var git = explorer.Git;
        var inRepository = GitPath.Length > 0 && git.Contains(GitPath);
        CanShowDiff = inRepository && IsFile && git.ChangeFor(GitPath) is not null;
        CanStage = inRepository && git.HasUnstagedChanges(GitPath);
        CanUnstage = inRepository && git.HasStagedChanges(GitPath);
        CanUndo = inRepository && git.HasChanges(GitPath);
        var ignorable = inRepository && node.Kind is NodeKind.File or NodeKind.Directory or NodeKind.Folder;
        CanUnignore = ignorable && node.GitState == GitFileState.Ignored;
        CanIgnore = ignorable && !CanUnignore;
        ShowGit = CanShowDiff || CanStage || CanUnstage || CanUndo || CanIgnore || CanUnignore;
        IsProjectNode = node.Kind == NodeKind.Project && HasPath;
        IsSolutionNode = node.Kind == NodeKind.Solution && HasPath && FileKinds.IsSolution(node.FullPath);
        CanConvertToSlnx = IsSolutionNode && Path.GetExtension(node.FullPath).Equals(".sln", StringComparison.OrdinalIgnoreCase);
        CanRemove = explorer.Workspace.IsSolutionProject(node);
        CanUnload = !IsUnloaded && CanRemove;
        // Open Containing Folder / Open in Terminal: anything on disk (a virtual solution folder has no path).
        CanOpenFolder = HasPath && node.Kind is NodeKind.File or NodeKind.Directory or NodeKind.Project or NodeKind.Solution or NodeKind.SolutionItems or NodeKind.Folder
                        && (File.Exists(node.FullPath) || Directory.Exists(node.FullPath));
    }

    /// <summary>The node is a real file or folder: Open Containing Folder and Open in Terminal apply.</summary>
    public bool CanOpenFolder { get; }

    /// <summary>The solution is a .sln: Convert to .slnx applies.</summary>
    public bool CanConvertToSlnx { get; }

    public ProjectTreeNode Node { get; }
    public ExplorerViewModel Explorer { get; }

    public bool IsFile { get; }
    public bool CanChange { get; }
    public bool HasPath { get; }
    /// <summary>Add > New Item / New Folder / Class: into the node's folder (a file's: next to it).</summary>
    public bool CanAdd { get; }
    public bool CanRefresh { get; }
    public bool IsProject { get; }
    /// <summary>A project node in a solution: Open Project File opens its .csproj.</summary>
    public bool IsProjectNode { get; }
    /// <summary>The solution node: Open Solution File opens its .sln/.slnx.</summary>
    public bool IsSolutionNode { get; }
    /// <summary>A project the user unloaded: Reload Project instead of the project items.</summary>
    public bool IsUnloaded { get; }
    /// <summary>A project of the open solution (loaded or not): Remove.</summary>
    public bool CanRemove { get; }
    /// <summary>A loaded project of the open solution: Unload Project.</summary>
    public bool CanUnload { get; }
    public bool CanBuild { get; }

    /// <summary>The path the Git items act on (the parameter of their commands).</summary>
    public string GitPath { get; }

    public bool ShowGit { get; }
    public bool CanShowDiff { get; }
    public bool CanStage { get; }
    public bool CanUnstage { get; }
    /// <summary>Git > Undo Changes: the file, or something in the folder, has changed since the last commit.</summary>
    public bool CanUndo { get; }
    public bool CanIgnore { get; }
    public bool CanUnignore { get; }

    /// <summary>The separator between Diff/Add/Unstage/Undo and the .gitignore item.</summary>
    public bool ShowGitSeparator => (CanShowDiff || CanStage || CanUnstage || CanUndo) && (CanIgnore || CanUnignore);
}
