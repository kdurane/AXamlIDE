using System;
using System.Collections.Specialized;
using System.IO;
using Avalonia.Threading;
using AXamlIDE.Models;
using AXamlIDE.Services.Git;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Services.Documents;

/// <summary>
/// The one recursive watcher over the open workspace: its repository's root when it's in one (so git's own files are
/// seen too: commits and branch switches made outside the IDE), else the workspace folder. Everything that wants to
/// hear about files changing on disk listens here instead of paying for a watcher of its own: the Git status
/// (GitStatusTracker), open tabs (FileChangeWatcher), the explorer (WorkspaceViewModel) and XAML completion's caches
/// (XamlCacheKeeper). Events are raised on the UI thread, one per path and change, not debounced.
/// </summary>
public sealed class WorkspaceFileWatcher : IDisposable
{
    private readonly GitService _git;
    private readonly WorkspaceModel _workspace;
    private FileSystemWatcher? _watcher;
    private int _workspaceVersion;

    public WorkspaceFileWatcher(GitService git, WorkspaceModel workspace)
    {
        _git = git;
        _workspace = workspace;
        workspace.WorkspaceRoots.CollectionChanged += OnWorkspaceChanged;
    }

    /// <summary>The folder being watched (with everything under it), or null when nothing is.</summary>
    public string? Root { get; private set; }

    /// <summary>The workspace closed or another opened: nothing is watched until <see cref="RootFound"/>.</summary>
    public event Action? WorkspaceChanging;

    /// <summary>
    /// The new workspace's watcher is running (or couldn't start: <see cref="Root"/> is then null). The argument is its
    /// repository's root, or null when it isn't in one.
    /// </summary>
    public event Action<string?>? RootFound;

    /// <summary>
    /// Any path under <see cref="Root"/> was written, created, deleted or renamed (a rename raises both paths),
    /// including .git, bin and obj: for listeners that filter for themselves.
    /// </summary>
    public event Action<string, WatcherChangeTypes>? AnyChanged;

    /// <summary>The OS dropped events (its buffer overflowed): listeners should re-read what they care about.</summary>
    public event Action? EventsMissed;

    /// <summary>A file in the working tree (not in .git, bin or obj) was written, created, deleted or renamed.</summary>
    public event Action<string>? FileChanged;

    /// <summary>
    /// Like <see cref="FileChanged"/>, but only for a file or folder that was created, deleted or renamed (both paths
    /// of a rename), not one that was written: what the explorer needs to follow the disk.
    /// </summary>
    public event Action<string>? FileAddedOrRemoved;

    /// <summary>Whether <paramref name="path"/> (a file or folder) is the watched folder or under it, so its changes are reported here.</summary>
    public bool Covers(string path)
    {
        if (Root is not { } root)
            return false;
        root = Path.TrimEndingDirectorySeparator(root);
        path = Path.TrimEndingDirectorySeparator(path);
        return path.Length == root.Length
            ? path.Equals(root, GitStatus.PathComparison)
            : path.Length > root.Length && path[root.Length] == Path.DirectorySeparatorChar && path.StartsWith(root, GitStatus.PathComparison);
    }

    /// <summary>The part of the path after ".git/" ("refs/heads/master"), or null when it isn't in a .git folder.</summary>
    public static string? GitFolderPart(string path)
    {
        var git = $"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}";
        var inGit = path.IndexOf(git, StringComparison.Ordinal);
        return inGit >= 0 ? path[(inGit + git.Length)..] : null;
    }

    /// <summary>Whether the path is in a bin or obj folder (build output).</summary>
    public static bool IsBuildOutput(string path)
    {
        var separator = Path.DirectorySeparatorChar;
        return path.Contains($"{separator}bin{separator}", StringComparison.Ordinal)
               || path.Contains($"{separator}obj{separator}", StringComparison.Ordinal);
    }

    private async void OnWorkspaceChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var version = ++_workspaceVersion;
        StopWatching();
        WorkspaceChanging?.Invoke();

        if (_workspace.RootDirectory is not { } directory)
            return;
        var repository = await _git.FindRepositoryRootAsync(directory);   // null outside a repository (or without git)
        if (version != _workspaceVersion)
            return;   // another workspace opened meanwhile

        Watch(repository ?? directory);
        RootFound?.Invoke(repository);
    }

    private void Watch(string root)
    {
        try
        {
            _watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024
            };
            // Saves made by writing a temp file and renaming it over the original arrive as Created/Renamed.
            _watcher.Changed += OnFileEvent;
            _watcher.Created += OnFileEvent;
            _watcher.Deleted += OnFileEvent;
            _watcher.Renamed += OnFileEvent;
            _watcher.Error += (_, _) => Dispatcher.UIThread.Post(() => EventsMissed?.Invoke());
            _watcher.EnableRaisingEvents = true;
            Root = Path.GetFullPath(root);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            StopWatching();   // no live updates; saves, window activation and Refresh still re-read
        }
    }

    // Raised on a thread-pool thread.
    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        var watcher = (FileSystemWatcher)sender;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(watcher, _watcher))
                return;   // the workspace changed since
            if (e is RenamedEventArgs renamed)
                Raise(renamed.OldFullPath, WatcherChangeTypes.Renamed);   // a rename removes the old path as well
            Raise(e.FullPath, e.ChangeType);
        });
    }

    private void Raise(string path, WatcherChangeTypes change)
    {
        AnyChanged?.Invoke(path, change);
        if (GitFolderPart(path) is not null || IsBuildOutput(path))
            return;
        FileChanged?.Invoke(path);
        if (change != WatcherChangeTypes.Changed)
            FileAddedOrRemoved?.Invoke(path);
    }

    private void StopWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
        Root = null;
    }

    public void Dispose() => StopWatching();
}
