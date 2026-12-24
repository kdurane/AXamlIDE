using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Threading;
using AXamlIDE.Models;
using AXamlIDE.Services.Documents;

namespace AXamlIDE.Services.Git;

/// <summary>
/// The Git status of the open workspace's repository, kept current: re-read when a workspace opens, when a
/// document is saved, and when files change on disk (heard from <see cref="WorkspaceFileWatcher"/>, which watches the
/// repository's root, git's own files included, so commits and branch switches made outside the IDE show up).
/// Changes are debounced, so a build or checkout causes one refresh.
/// <see cref="Changed"/> is raised on the UI thread after every refresh.
/// </summary>
public sealed class GitStatusTracker : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(400);

    private readonly GitService _git;
    private readonly DispatcherTimer _timer;
    private bool _refreshing;
    private bool _refreshAgain;
    private int _workspaceVersion;
    private int _expectedRootVersion;   // the version a root found for the opening workspace belongs to

    public GitStatusTracker(GitService git, WorkspaceFileWatcher watcher, DocumentManager documents)
    {
        _git = git;
        _timer = new DispatcherTimer { Interval = Debounce };
        _timer.Tick += async (_, _) =>
        {
            _timer.Stop();
            await RefreshAsync();
        };

        watcher.WorkspaceChanging += OnWorkspaceChanging;
        watcher.RootFound += OnRootFound;
        watcher.AnyChanged += (path, _) =>
        {
            if (RepositoryRoot is not null && Matters(path))
                RequestRefresh();
        };
        watcher.EventsMissed += RequestRefresh;   // just re-read
        documents.Saved += _ => RequestRefresh();
    }

    /// <summary>The repository the workspace is in, or null (no workspace, or not in a repository).</summary>
    public string? RepositoryRoot { get; private set; }

    /// <summary>The last status read, or null outside a repository.</summary>
    public GitStatus? Current { get; private set; }

    public event Action? Changed;

    /// <summary>
    /// Show <paramref name="status"/> as if git had just reported it, for the designer's sample data (SampleData/DesignData):
    /// a refresh already under way is dropped, so it can't replace it.
    /// </summary>
    internal void ShowForDesign(GitStatus status)
    {
        ++_workspaceVersion;
        RepositoryRoot = status.RepositoryRoot;
        Current = status;
        Changed?.Invoke();
    }

    /// <summary>
    /// A repository was just made at the workspace's folder (Initialize Repository): show it. The workspace's
    /// watcher already covers that folder, so its changes are heard without restarting anything.
    /// </summary>
    public async Task UseNewRepositoryAsync(string repositoryRoot)
    {
        RepositoryRoot = Path.GetFullPath(repositoryRoot);
        await RefreshAsync();
    }

    /// <summary>Refresh soon (several requests close together become one refresh).</summary>
    public void RequestRefresh()
    {
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>Re-read the status now. If a refresh is already running, one more follows it.</summary>
    public async Task RefreshAsync()
    {
        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }

        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                var version = _workspaceVersion;
                var root = RepositoryRoot;
                GitStatus? status = null;
                if (root is not null)
                {
                    try
                    {
                        status = await _git.GetStatusAsync(root);
                    }
                    catch (GitException)
                    {
                        // e.g. the repository was deleted; show nothing rather than stale state
                    }
                }

                if (version == _workspaceVersion)   // the workspace didn't change while git ran
                {
                    Current = status;
                    Changed?.Invoke();
                }
            } while (_refreshAgain);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void OnWorkspaceChanging()
    {
        ++_workspaceVersion;
        RepositoryRoot = null;
        Current = null;
        Changed?.Invoke();
        _expectedRootVersion = _workspaceVersion;
    }

    private async void OnRootFound(string? repositoryRoot)
    {
        if (_expectedRootVersion != _workspaceVersion || repositoryRoot is null)
            return;   // the design data showed a status meanwhile (ShowForDesign), or not a repository
        RepositoryRoot = repositoryRoot;
        await RefreshAsync();
    }

    // ------------------------------------------------------------- which changes matter

    /// <summary>
    /// Whether a change to this path can change the status. Inside .git only the index, HEAD and refs do
    /// (not objects, logs or lock files); build output (bin, obj) is skipped so a build doesn't refresh constantly.
    /// </summary>
    private static bool Matters(string path)
    {
        if (WorkspaceFileWatcher.GitFolderPart(path) is { } inside)
            return !inside.EndsWith(".lock", StringComparison.Ordinal)
                   && (inside is "index" or "HEAD" or "MERGE_HEAD" || inside.StartsWith("refs", StringComparison.Ordinal));
        return !WorkspaceFileWatcher.IsBuildOutput(path);
    }

    public void Dispose() => _timer.Stop();
}
