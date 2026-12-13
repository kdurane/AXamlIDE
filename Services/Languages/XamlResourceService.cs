using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Workspace;
using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Services.Languages;

/// <summary>A project's resources and how often each key is used, for the Resources panel and quick fixes.</summary>
/// <param name="ProjectPath">The .csproj they're from (null: a loose folder, the workspace's own files).</param>
public sealed record XamlResourceSnapshot(string? ProjectPath, IReadOnlyList<XamlResource> Resources, IReadOnlyDictionary<string, int> Uses)
{
    public static readonly XamlResourceSnapshot Empty = new(null, [], new Dictionary<string, int>());
}

/// <summary>
/// Reads the resources of the project a file is in (<see cref="XamlResourceIndex"/>): every .axaml file under the
/// project's folder, skipping bin/ and obj/. Open files are read from the editor, so unsaved keys show; the rest
/// from disk, kept until the file's write time changes. Uses are counted over the same .axaml files and the .cs ones.
/// </summary>
public sealed class XamlResourceService(WorkspaceModel workspace, DocumentManager documents)
{
    private sealed record CachedFile(DateTime WriteTime, string Text, IReadOnlyList<XamlResource> Resources);

    private readonly ConcurrentDictionary<string, CachedFile> _files = new(StringComparer.Ordinal);

    /// <summary>The resources of <paramref name="documentPath"/>'s project; empty when it isn't in one.</summary>
    public async Task<XamlResourceSnapshot> GetAsync(string documentPath)
    {
        var project = workspace.FindProjectForDocument(documentPath);
        var folder = project is not null ? Path.GetDirectoryName(project) : Path.GetDirectoryName(documentPath);
        if (folder is null || !Directory.Exists(folder))
            return XamlResourceSnapshot.Empty;

        // Open documents' text is read here, on the UI thread; the files on disk on a worker.
        var open = documents.Documents
            .Where(d => d.Path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .ToDictionary(d => d.Path, d => d.Document.Text, StringComparer.Ordinal);

        return await Task.Run(() =>
        {
            var resources = new List<XamlResource>();
            var texts = new List<string>();
            foreach (var path in SourceFiles(folder))
            {
                var isXaml = FileKinds.IsAxaml(path);
                if (open.TryGetValue(path, out var unsaved))
                {
                    texts.Add(unsaved);
                    if (isXaml)
                        resources.AddRange(XamlResourceIndex.Read(path, unsaved));
                    continue;
                }
                if (Read(path, isXaml) is not { } file)
                    continue;
                texts.Add(file.Text);
                resources.AddRange(file.Resources);
            }
            var resolved = XamlResourceIndex.ResolveColors(resources);
            var uses = XamlResourceIndex.CountUses(resolved.Select(r => r.Key), texts);
            return new XamlResourceSnapshot(project, resolved, uses);
        });
    }

    private CachedFile? Read(string path, bool isXaml)
    {
        try
        {
            var writeTime = File.GetLastWriteTimeUtc(path);
            if (_files.TryGetValue(path, out var cached) && cached.WriteTime == writeTime)
                return cached;
            var text = File.ReadAllText(path);
            var file = new CachedFile(writeTime, text, isXaml ? XamlResourceIndex.Read(path, text) : []);
            _files[path] = file;
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The .axaml and .cs files under the folder, not in bin/, obj/ or hidden folders.</summary>
    private static IEnumerable<string> SourceFiles(string folder)
    {
        var pending = new Stack<string>([folder]);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            string[] entries;
            try
            {
                entries = Directory.GetFileSystemEntries(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                var name = Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    if (!(name.StartsWith('.') || name is "bin" or "obj" or "node_modules"))
                        pending.Push(entry);
                }
                else if (FileKinds.IsAxaml(entry) || name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    yield return entry;
            }
        }
    }
}
