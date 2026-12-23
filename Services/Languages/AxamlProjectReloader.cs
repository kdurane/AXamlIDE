using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Threading;
using AXamlIDE.Models;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Services.Languages;

/// <summary>
/// Gets the C# language server to load a project again when an .axaml file in it is added, renamed or deleted, so a
/// new view's code-behind sees its InitializeComponent.
///
/// The server only reloads a project when its project file changes or a .cs (.cshtml, .razor) file is added or removed
/// under it. Avalonia's generator only reads an .axaml that the project's build lists for it, and that list is only
/// rebuilt on a reload. So a new view whose .axaml arrives after its .axaml.cs (or on its own, or renamed) shows CS0103
/// until something else reloads the project, while dotnet build is fine. Nothing in the server's protocol (or what our
/// extension can reach) asks for a reload, and sending project/open again does nothing for a project it has loaded.
/// What it does watch is the project file, so this updates the project file's write time. The content isn't changed,
/// and an open tab of it isn't told it changed on disk.
/// </summary>
public sealed class AxamlProjectReloader
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(500);

    private readonly WorkspaceModel _workspace;
    private readonly LspManager _servers;
    private readonly FileChangeWatcher _tabs;
    private readonly HashSet<string> _pending = [with(GitStatus.PathComparer)];
    private readonly DispatcherTimer _timer;

    public AxamlProjectReloader(WorkspaceFileWatcher disk, WorkspaceModel workspace, LspManager servers, FileChangeWatcher tabs)
    {
        _workspace = workspace;
        _servers = servers;
        _tabs = tabs;
        _timer = new DispatcherTimer { Interval = Quiet };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            ReloadPending();
        };
        disk.FileAddedOrRemoved += OnFileAddedOrRemoved;
        disk.WorkspaceChanging += () =>
        {
            _timer.Stop();
            _pending.Clear();
        };
    }

    // .axaml and .paml are the files Avalonia's build gives its generator by default (AvaloniaXaml items).
    private static bool IsAvaloniaXaml(string path)
        => path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".paml", StringComparison.OrdinalIgnoreCase);

    private void OnFileAddedOrRemoved(string path)
    {
        if (!IsAvaloniaXaml(path) || Directory.Exists(path))
            return;
        _pending.Add(path);
        _timer.Stop();   // restart: a rename, or a view and its code-behind, come as several events
        _timer.Start();
    }

    private void ReloadPending()
    {
        var files = new List<string>(_pending);
        _pending.Clear();
        // A server that hasn't loaded the projects yet will read them as they are now.
        if (!_servers.HasLoadedProjects(LanguageIds.CSharp))
            return;

        var projects = new HashSet<string>(GitStatus.PathComparer);
        foreach (var file in files)
        {
            try
            {
                if (_workspace.FindProjectForDocument(file) is { } project)
                    projects.Add(project);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // its folder went too: nothing to reload for it
            }
        }

        foreach (var project in projects)
        {
            try
            {
                File.SetLastWriteTimeUtc(project, DateTime.UtcNow);
                _tabs.Accept(project);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // read-only or gone: the error stays until the project is reloaded another way
            }
        }
    }
}
