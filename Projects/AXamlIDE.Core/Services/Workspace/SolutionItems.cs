using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using AXamlIDE.Models;
using AXamlIDE.Services.Git;

namespace AXamlIDE.Services.Workspace;

/// <summary>
/// What the solution tree's Solution Items folder holds: the files the solution lists itself, and the files beside it
/// that no project shows (.editorconfig, .gitignore, README.md, Directory.Build.props, global.json...), and the
/// .github folder beside it (build workflows, issue templates).
/// </summary>
public static class SolutionItems
{
    /// <summary>The node, or null when there are no such files.</summary>
    /// <param name="projects">The solution's loaded projects.</param>
    public static ProjectTreeNode? CreateNode(string solutionPath, IEnumerable<string> projects, MsBuildHostClient host)
    {
        var folder = FolderOf(solutionPath);
        var gitHub = Path.Combine(folder, ".github");
        string[] folders = Directory.Exists(gitHub) ? [gitHub] : [];
        // A workflow the solution lists as well shows once, in its folder.
        var files = Find(solutionPath, projects, host)
            .Where(file => folders.Length == 0 || !file.StartsWith(gitHub + Path.DirectorySeparatorChar, GitStatus.PathComparison))
            .ToList();
        return files.Count + folders.Length == 0 ? null : ProjectTreeNode.CreateSolutionItems(folder, files, folders);
    }

    private static string FolderOf(string solutionPath) => Path.GetDirectoryName(Path.GetFullPath(solutionPath))!;

    private static List<string> Find(string solutionPath, IEnumerable<string> projects, MsBuildHostClient host)
    {
        var folder = FolderOf(solutionPath);
        var projectPaths = projects.ToList();
        var shown = new HashSet<string>(projectPaths, GitStatus.PathComparer);
        // Only a project in the solution's own folder has these files in plain sight; one further down that links
        // ../README.md, say, doesn't count.
        foreach (var project in projectPaths.Where(path => GitStatus.PathComparer.Equals(Path.GetDirectoryName(path), folder)))
        {
            try
            {
                shown.UnionWith(host.GetProjectContents(project).Files);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                // It can't be evaluated, so its node shows no files: they're reachable from here instead.
            }
        }

        return
        [
            .. ListedFiles(solutionPath, folder)
                .Concat(FilesIn(folder).Where(file => !shown.Contains(file) && !IsPersonalOrSolution(file)))
                .Distinct(GitStatus.PathComparer)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
        ];
    }

    private static string[] FilesIn(string folder)
    {
        try
        {
            return Directory.GetFiles(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Solution files (the tree's root opens this one), IDEs' per-user files, and what the system leaves in folders.</summary>
    private static bool IsPersonalOrSolution(string file)
        => FileKinds.IsSolution(file)
           || Path.GetExtension(file).ToLowerInvariant() is ".slnf" or ".user" or ".suo"
           || Path.GetFileName(file) is ".git" or ".DS_Store" or "Thumbs.db" or "desktop.ini";

    /// <summary>The files in the solution's own folders (File in a .slnx, a SolutionItems section in a .sln) that exist.</summary>
    private static List<string> ListedFiles(string solutionPath, string folder)
    {
        try
        {
            var listed = Path.GetExtension(solutionPath).Equals(".slnx", StringComparison.OrdinalIgnoreCase)
                ? XDocument.Load(solutionPath).Descendants()
                    .Where(element => element.Name.LocalName == "File")
                    .Select(element => element.Attribute("Path")?.Value)
                : ListedInSln(File.ReadLines(solutionPath));
            return
            [
                .. listed.Where(path => !string.IsNullOrWhiteSpace(path))
                    .Select(path => Path.GetFullPath(Path.Combine(folder, path!.Replace('\\', Path.DirectorySeparatorChar))))
                    .Where(File.Exists)
            ];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return [];   // half-written, say: the files beside it still show
        }
    }

    /// <summary>The lines between ProjectSection(SolutionItems) and EndProjectSection: "docs\guide.md = docs\guide.md".</summary>
    private static IEnumerable<string?> ListedInSln(IEnumerable<string> lines)
    {
        var inItems = false;
        foreach (var line in lines.Select(line => line.Trim()))
        {
            if (line.StartsWith("ProjectSection(SolutionItems)", StringComparison.OrdinalIgnoreCase))
                inItems = true;
            else if (line.StartsWith("EndProjectSection", StringComparison.OrdinalIgnoreCase))
                inItems = false;
            else if (inItems && line.IndexOf(" = ", StringComparison.Ordinal) is > 0 and var equals)
                yield return line[..equals];
        }
    }
}
