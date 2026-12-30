using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Models;

public enum NodeKind { Directory, File, Solution, Project, Folder, Placeholder, Dependency, SolutionItems }

/// <summary>
/// One node in either the plain filesystem tree (Open Folder) or the solution tree
/// (Open Solution). Both share this type - only how each node's children get
/// produced differs, via the populator delegate. Nodes with a populator get a
/// throwaway "Loading..." child so the expander arrow shows before anything has been
/// fetched; Populate/PopulateAsync swaps it for the real content, once.
/// </summary>
public class ProjectTreeNode : ITreeNode
{
    /// <summary>One per node (not shared): the explorer's flat list needs each row to be a different object.</summary>
    private static ProjectTreeNode LoadingPlaceholder() => new("Loading...", string.Empty, NodeKind.Placeholder, null);

    public string Name { get; }
    public string FullPath { get; }
    public NodeKind Kind { get; }
    public ObservableCollection<ProjectTreeNode> Children { get; } = [];
    System.Collections.IList ITreeNode.TreeChildren => Children;

    /// <summary>A solution's project that was unloaded (Unload Project): shown dimmed with no children, not evaluated.</summary>
    public bool IsUnloaded { get; private init; }
    /// <summary>Bound two-way to the tree; raises PropertyChanged so a reload can re-expand folders.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
                return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    private bool _isExpanded;

    /// <summary>The node's Git state, for its colour in the explorer (set by ViewModels/GitTreeDecorator).</summary>
    public GitFileState GitState
    {
        get => _gitState;
        set
        {
            if (_gitState == value)
                return;
            _gitState = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GitState)));
        }
    }

    private GitFileState _gitState;

    /// <summary>The explorer shows a text box in place of the name while this is set (inline rename).</summary>
    public bool IsRenaming
    {
        get => _isRenaming;
        set
        {
            if (_isRenaming == value)
                return;
            _isRenaming = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRenaming)));
        }
    }

    private bool _isRenaming;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Icon => Kind switch
    {
        NodeKind.Directory => "Icon.Folder",
        NodeKind.Solution => "Icon.SolutionTiles",
        NodeKind.Project => "Icon.CSharpProject",
        NodeKind.Folder or NodeKind.SolutionItems => "Icon.Folder",
        NodeKind.Placeholder => "Icon.DotsHorizontal",
        NodeKind.File => FileIcon(FullPath),
        NodeKind.Dependency => _dependencyIcon ?? "",
        _ => ""
    };

    /// <summary>The icon (path data) for a file by its extension; also used by Add New Item's template list.</summary>
    public static string FileIcon(string path) => path switch
    {
        _ when FileKinds.IsAxaml(path) => "Icon.AxamlFile",
        _ when path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) => "Icon.CodeJson",
        _ when FileKinds.IsCSharp(path) => "Icon.CSharp",
        _ when path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) => "Icon.FileDocumentOutline",
        _ when path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".targets", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".config", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".resx", StringComparison.OrdinalIgnoreCase) => "Icon.CodeXml",
        _ => "Icon.FileOutline"
    };

    private string? _dependencyIcon;

    private readonly Func<IEnumerable<ProjectTreeNode>>? _populator;
    private bool _populated;
    public bool NeedsPopulating => _populator is not null && !_populated;

    public ProjectTreeNode(string name, string fullPath, NodeKind kind, Func<IEnumerable<ProjectTreeNode>>? populator)
    {
        Name = name;
        FullPath = fullPath;
        Kind = kind;
        _populator = populator;

        if (populator is not null)
            Children.Add(LoadingPlaceholder());
    }

    /// <summary>Synchronous populate - fine for cheap populators (directories, the .sln parse).</summary>
    public void Populate()
    {
        if (_populated || _populator is null) return;
        _populated = true;

        Children.Clear();
        foreach (var child in _populator())
            Children.Add(child);
    }

    public void Reset()
    {
        _populated = false;
        Children.Clear();
        if (_populator is not null)
            Children.Add(LoadingPlaceholder());
    }

    /// <summary>
    /// Runs the populator on the thread pool (project evaluation goes through the MSBuild
    /// host and can take seconds), then fills Children back on the caller's (UI) context.
    /// </summary>
    public async Task PopulateAsync()
    {
        if (_populated || _populator is null) return;
        _populated = true;   // set first so a second Expanded event can't start another run

        try
        {
            var children = await Task.Run(() => _populator().ToList());

            Children.Clear();
            foreach (var child in children)
                Children.Add(child);
        }
        catch (Exception ex)
        {
            Children.Clear();
            Children.Add(new ProjectTreeNode($"Failed: {ex.Message}", string.Empty, NodeKind.Placeholder, null));
        }
    }

    // ---- Filesystem tree (Open Folder) ----

    public static ProjectTreeNode CreateDirectory(string path)
    {
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
        return new ProjectTreeNode(string.IsNullOrEmpty(name) ? path : name, path, NodeKind.Directory,
            () => EnumerateDirectory(path));
    }

    private static List<ProjectTreeNode> EnumerateDirectory(string path)
    {
        List<ProjectTreeNode> nodes;
        try
        {
            var dirs = Directory.EnumerateDirectories(path).Where(d => !IsGitData(d)).OrderBy(d => d).Select(CreateDirectory);
            var files = Directory.EnumerateFiles(path).Where(f => !IsGitData(f)).OrderBy(f => f)
                .Select(f => new ProjectTreeNode(Path.GetFileName(f), f, NodeKind.File, null));
            nodes = [.. dirs, .. GroupCodeBehindFiles(files)];
        }
        catch (UnauthorizedAccessException)
        {
            // Folder we can't read - leave it empty rather than blow up the tree.
            nodes = [];
        }
        return nodes;
    }

    /// <summary>Git's own data: the .git folder (a file in a worktree or submodule). Other dot files and folders show.</summary>
    private static bool IsGitData(string path) => Path.GetFileName(path) == ".git";

    public static IEnumerable<ProjectTreeNode> GroupCodeBehindFiles(IEnumerable<ProjectTreeNode> nodes)
    {
        var items = nodes.ToList();
        var files = items
            .Where(node => node.Kind == NodeKind.File && !string.IsNullOrEmpty(node.FullPath))
            .ToList();
        var byPath = files.ToDictionary(node => node.FullPath, StringComparer.OrdinalIgnoreCase);
        var codeBehindPaths = files
            .Where(node => FileKinds.IsAxaml(node.FullPath))
            .Select(node => node.FullPath + ".cs")
            .Where(byPath.ContainsKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var node in items)
        {
            if (node.Kind == NodeKind.File && codeBehindPaths.Contains(node.FullPath))
                continue;

            if (node.Kind == NodeKind.File
                && FileKinds.IsAxaml(node.FullPath)
                && byPath.TryGetValue(node.FullPath + ".cs", out var codeBehind))
                node.Children.Add(codeBehind);

            yield return node;
        }
    }

    // ---- Solution tree (Open Solution) ----

    /// <param name="unloaded">Projects shown as unloaded: no children, never evaluated.</param>
    /// <param name="solutionItems">The Solution Items node (see SolutionItems), or null when there's nothing to put in it.</param>
    public static ProjectTreeNode CreateSolution(string solutionPath, IReadOnlyList<(string Name, string Path)> projects, MsBuildHostClient host,
        IReadOnlySet<string>? unloaded = null, ProjectTreeNode? solutionItems = null)
        => new(Path.GetFileNameWithoutExtension(solutionPath), solutionPath, NodeKind.Solution,
            () => (solutionItems is null ? Enumerable.Empty<ProjectTreeNode>() : [solutionItems])
                .Concat(projects.Select(p => unloaded?.Contains(p.Path) == true
                    ? new ProjectTreeNode(p.Name, p.Path, NodeKind.Project, null) { IsUnloaded = true }
                    : CreateProject(p.Name, p.Path, host))));

    /// <summary>The solution's files that belong to no project. <paramref name="folder"/> is the solution's folder,
    /// where new items and pasted files go. <paramref name="folders"/> come first and show what's in them on disk.</summary>
    public static ProjectTreeNode CreateSolutionItems(string folder, IEnumerable<string> files, IEnumerable<string>? folders = null)
    {
        var children = (folders ?? []).Select(CreateDirectory)
            .Concat(files.Select(file => new ProjectTreeNode(Path.GetFileName(file), file, NodeKind.File, null)))
            .ToList();
        var node = new ProjectTreeNode("Solution Items", folder, NodeKind.SolutionItems, () => children);
        node.Populate();
        return node;
    }

    private static ProjectTreeNode CreateProject(string name, string csprojPath, MsBuildHostClient host)
        => new(name, csprojPath, NodeKind.Project, () => SolutionLoader.LoadProjectItems(host, csprojPath));

    // ---- Project tree (a .csproj opened on its own) ----

    /// <summary>A project opened without a solution: the project is the root, shown as it is inside a solution.</summary>
    public static ProjectTreeNode CreateProjectRoot(string csprojPath, MsBuildHostClient host)
        => CreateProject(Path.GetFileNameWithoutExtension(csprojPath), csprojPath, host);

    /// <summary>An entry under a project's Dependencies node (see DependencyTree): a category, package, framework,
    /// project, analyzer or assembly. <paramref name="fullPath"/> is the file behind it when there is one, else "".</summary>
    public static ProjectTreeNode CreateDependency(string name, string icon, string fullPath, Func<IEnumerable<ProjectTreeNode>>? children)
        => new(name, fullPath, NodeKind.Dependency, children) { _dependencyIcon = icon };

    /// <summary>Folders under a project are fully known once the project has been evaluated
    /// (no further disk I/O), so this populates itself immediately. <paramref name="fullPath"/> is the
    /// folder on disk (for paste, rename, Copy Path).</summary>
    public static ProjectTreeNode CreateFolder(string name, string fullPath, IEnumerable<ProjectTreeNode> children)
    {
        var childList = children.ToList();
        var node = new ProjectTreeNode(name, fullPath, NodeKind.Folder, () => childList);
        node.Populate();
        return node;
    }
}
