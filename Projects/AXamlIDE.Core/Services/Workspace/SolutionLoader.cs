using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AXamlIDE.Models;

namespace AXamlIDE.Services.Workspace;

/// <summary>
/// Parses a .sln file for its project list, then asks the isolated
/// MSBuild host process to evaluate each .csproj — this class itself
/// never references Microsoft.Build.* at all. See MSBuildHostClient for
/// why that separation exists.
/// </summary>
public static class SolutionLoader
{
    private static readonly Regex ProjectLineRegex = new(
        "^Project\\(\"\\{[0-9A-F-]+\\}\"\\)\\s*=\\s*\"([^\"]+)\",\\s*\"([^\"]+)\"",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <param name="unloaded">Projects the user unloaded: listed, but not evaluated (so their references aren't followed).</param>
    public static ProjectTreeNode LoadSolution(string solutionPath, MsBuildHostClient host, IReadOnlySet<string>? unloaded = null)
    {
        var solutionDir = Path.GetDirectoryName(solutionPath)!;
        var projects = new List<(string Name, string Path)>();
        var projectPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Path.GetExtension(solutionPath).Equals(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            var document = XDocument.Load(solutionPath);
            foreach (var project in document.Descendants().Where(element => element.Name.LocalName == "Project"))
            {
                var projectReference = project.Attribute("Path")?.Value;
                if (string.IsNullOrWhiteSpace(projectReference))
                    continue;

                AddProject(Path.GetFileNameWithoutExtension(projectReference), projectReference);
            }
        }
        else
        {
            foreach (var line in File.ReadLines(solutionPath))
            {
                var match = ProjectLineRegex.Match(line);
                if (!match.Success) continue;

                var name = match.Groups[1].Value;
                var relativePath = match.Groups[2].Value;
                AddProject(name, relativePath);
            }
        }

        void AddProject(string name, string relativePath)
        {
            if (!FileKinds.IsProject(relativePath))
                return;

            // .sln files (written on Windows) separate folders with '\', which isn't a separator on Linux/macOS.
            relativePath = relativePath.Replace('\\', Path.DirectorySeparatorChar);
            var fullPath = Path.GetFullPath(Path.Combine(solutionDir, relativePath));
            if (File.Exists(fullPath) && projectPaths.Add(fullPath))
                projects.Add((name, fullPath));
        }

        for (var i = 0; i < projects.Count; i++)
        {
            if (unloaded?.Contains(projects[i].Path) == true)
                continue;
            string[] references;
            try
            {
                references = [.. host.GetProjectFacts(projects[i].Path).References];
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                Debug.WriteLine($"[solution] Could not evaluate references in '{projects[i].Path}': {ex.Message}");
                continue;
            }

            foreach (var referencePath in references)
            {
                var fullPath = Path.GetFullPath(referencePath);
                if (!FileKinds.IsProject(fullPath)
                    || !File.Exists(fullPath)
                    || !projectPaths.Add(fullPath))
                    continue;

                projects.Add((Path.GetFileNameWithoutExtension(fullPath), fullPath));
            }
        }

        projects.Sort((a, b) => StringComparer.InvariantCultureIgnoreCase.Compare(a.Name, b.Name));
        var loaded = projects.Select(project => project.Path).Where(path => unloaded?.Contains(path) != true);
        return ProjectTreeNode.CreateSolution(solutionPath, projects, host, unloaded, SolutionItems.CreateNode(solutionPath, loaded, host));
    }

    /// <summary>A project's children: Dependencies, then its folders and files.</summary>
    public static IEnumerable<ProjectTreeNode> LoadProjectItems(MsBuildHostClient host, string csprojPath)
    {
        var contents = host.GetProjectContents(csprojPath);
        var projectDir = Path.GetDirectoryName(csprojPath)!;
        var folders = contents.Folders.Concat(FoldersOnDisk(projectDir));   // empty folders show too
        return [DependencyTree.Create(csprojPath, contents), .. BuildFolderTree(projectDir, contents.Files, folders)];
    }

    /// <summary>
    /// Every folder under the project on disk, even empty ones(an SDK-style project takes in
    /// whatever is put there). Skips bin, obj and hidden folders (.git, .vs, .idea).
    /// </summary>
    private static IEnumerable<string> FoldersOnDisk(string folder)
    {
        List<string> subfolders;
        try
        {
            subfolders = [.. Directory.EnumerateDirectories(folder)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;   // a folder we can't read: leave it out
        }

        foreach (var subfolder in subfolders)
        {
            var name = Path.GetFileName(subfolder);
            if (name is "bin" or "obj" || name.StartsWith('.'))
                continue;
            yield return subfolder;
            foreach (var deeper in FoldersOnDisk(subfolder))
                yield return deeper;
        }
    }

    /// <summary>Groups a flat file list into nested folders based on each file's
    /// path relative to the project directory. This mirrors the physical
    /// layout on disk rather than any "logical" grouping an IDE might apply for
    /// linked files living outside the project folder — a deliberate
    /// simplification for now. <paramref name="folders"/> are the project's
    /// Folder items, which show even when empty.</summary>
    private static IEnumerable<ProjectTreeNode> BuildFolderTree(string projectDir, IEnumerable<string> files, IEnumerable<string> folders)
    {
        var root = new Dictionary<string, object>();

        foreach (var folder in folders.Select(folder => Path.GetRelativePath(projectDir, folder)))
        {
            if (folder != "." && !folder.StartsWith(".."))
                Descend(folder.Split(Path.DirectorySeparatorChar), folderOnly: true);
        }

        foreach (var file in files)
        {
            var parts = Path.GetRelativePath(projectDir, file).Split(Path.DirectorySeparatorChar);
            Descend(parts, folderOnly: false)[parts[^1]] = file;
        }

        return ToNodes(root, projectDir);

        // Walks (creating as needed) the folders in parts - all of them, or all but the last (the file name).
        Dictionary<string, object> Descend(string[] parts, bool folderOnly)
        {
            var current = root;
            for (var i = 0; i < parts.Length - (folderOnly ? 0 : 1); i++)
            {
                if (current.TryGetValue(parts[i], out var next) && next is Dictionary<string, object> nextDict)
                {
                    current = nextDict;
                }
                else
                {
                    var newDict = new Dictionary<string, object>();
                    current[parts[i]] = newDict;
                    current = newDict;
                }
            }

            return current;
        }
    }

    private static IEnumerable<ProjectTreeNode> ToNodes(Dictionary<string, object> level, string directory)
    {
        var ordered = level.OrderBy(kv => kv.Value is Dictionary<string, object> ? 0 : 1).ThenBy(kv => kv.Key);

        var nodes = ordered.Select(kv =>
        {
            var (name, value) = kv;
            return value switch
            {
                Dictionary<string, object> children => ProjectTreeNode.CreateFolder(name, Path.Combine(directory, name),
                    ToNodes(children, Path.Combine(directory, name))),
                string path => new ProjectTreeNode(name, path, NodeKind.File, null),
                _ => throw new InvalidOperationException("Unexpected node value.")
            };
        });

        return ProjectTreeNode.GroupCodeBehindFiles(nodes);
    }
}
