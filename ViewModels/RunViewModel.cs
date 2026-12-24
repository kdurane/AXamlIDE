using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Debugging;
using AXamlIDE.Services.Diagnostics;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Running;
using AXamlIDE.Services.Workspace;
using AXamlIDE.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>What the Build menu's three commands do (Build, Rebuild and Clean).</summary>
public enum BuildKind { Build, Rebuild, Clean }

/// <summary>How the last build went (Build, Rebuild, Clean, or the build before Run / Debug).</summary>
public sealed record BuildOutcome(DateTime Finished, string What, bool Succeeded, int Errors, int Warnings);

/// <summary>
/// Build, run and (in RunViewModel.Debug.cs) debug a project, plus the Output and Console
/// text they produce. Run and Debug start the startup project (RunViewModel.Startup.cs) unless a
/// project node is passed as the command parameter (the explorer's menu); Build builds the project
/// selected in the explorer, else the startup project. All use the toolbar's configuration.
///
/// Talks out through messages: StatusMessage, ShowToolTabMessage, and (while debugging)
/// NavigateToDebugLocationMessage / DebugSnapshotChangedMessage for the editor.
/// </summary>
public sealed partial class RunViewModel : ObservableObject, IDisposable
{
    private readonly DotNetProjectRunner _projectRunner = new();
    private readonly WorkspaceModel _workspace;
    private readonly WorkspaceViewModel _explorer;
    private readonly DocumentManager _documents;
    private readonly DocumentSaveService _saver;
    private readonly IDialogService _dialogs;
    private readonly Services.Settings.IEditorSettings _settings;
    private readonly IMessenger _messenger;
    private readonly ClosedFileBreakpoints _closedBreakpoints;
    private readonly RunTerminalViewModel _runTerminal;
    private readonly Services.Preview.LiveTreeService _liveTree;   // the Live Visual Tree's hook, for programs run or debugged
    private readonly Services.Preview.XamlHotReloadService _hotReload;
    private readonly Services.Preview.CSharpHotReloadService _codeReload;
    private bool _runStopRequested;
    private bool _debugStopRequested;   // Stop pressed while debugging: the program's exit code is ours, not a failure

    public RunViewModel(
        WorkspaceModel workspace,
        WorkspaceViewModel explorer,
        DocumentManager documents,
        DocumentSaveService saver,
        IDialogService dialogs,
        Services.Settings.IEditorSettings settings,
        ClosedFileBreakpoints closedBreakpoints,
        RunTerminalViewModel runTerminal,
        IMessenger messenger,
        Services.Editor.DebugSnapshotTracker debugSnapshots,
        Services.Preview.LiveTreeService liveTree,
        Services.Preview.XamlHotReloadService hotReload,
        Services.Preview.CSharpHotReloadService codeReload)
    {
        _liveTree = liveTree;
        _hotReload = hotReload;
        _codeReload = codeReload;
        _runTerminal = runTerminal;
        _settings = settings;
        settings.PropertyChanged += OnSettingsChanged;
        _workspace = workspace;
        _explorer = explorer;
        _documents = documents;
        _saver = saver;
        _dialogs = dialogs;
        _messenger = messenger;
        messenger.Register<RunToCursorMessage>(this);
        messenger.Register<SetNextStatementMessage>(this);
        ConsoleInput = new DebugConsoleInputViewModel(debugSnapshots, messenger, AppendConsoleOutput);

        _projectRunner.OutputReceived += AppendProcessOutput;

        // Breakpoints are synced to the debugger: open documents' and closed files'.
        _documents.Opened += TrackDocument;
        _documents.Closing += UntrackDocument;
        _closedBreakpoints = closedBreakpoints;
        closedBreakpoints.Changed += OnFileBreakpointsChanged;

        explorer.Opened += OnWorkspaceOpened;
        explorer.Closed += OnWorkspaceClosed;
    }

    public ObservableCollection<string> BuildOutput { get; } = [];
    public ObservableCollection<string> ConsoleOutput { get; } = [];

    /// <summary>The Debug Console's input line: evaluate expressions while paused.</summary>
    public DebugConsoleInputViewModel ConsoleInput { get; }

    /// <summary>A Run or Debug session is going (the toolbar's play button is a stop button then).</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(HotReloadCommand))] public partial bool IsRunning { get; set; }
    [ObservableProperty] private partial bool IsBusy { get; set; }

    /// <summary>The last build's result this session, or null before the first.</summary>
    public BuildOutcome? LastBuild { get; private set; }

    // ---------------------------------------------------------------- build

    /// <summary>
    /// Build (the Build menu, Ctrl+Shift+B and the top bar's button): the open
    /// solution, else the startup project, else the explorer selection's project (asking when that's ambiguous too).
    /// Rebuild and Clean act on the same thing.
    /// </summary>
    [RelayCommand]
    private Task Build() => BuildWorkspaceAsync(BuildKind.Build);

    /// <summary>Rebuild Solution (Ctrl+Alt+F7): everything again, ignoring what's up to date.</summary>
    [RelayCommand]
    private Task Rebuild() => BuildWorkspaceAsync(BuildKind.Rebuild);

    /// <summary>Clean Solution: delete the build output of the toolbar's configuration.</summary>
    [RelayCommand]
    private Task Clean() => BuildWorkspaceAsync(BuildKind.Clean);

    /// <summary>The explorer's "Build" on a project (or a file in it); null = the explorer's selection.</summary>
    [RelayCommand]
    private Task BuildProject(ProjectTreeNode? selection) => BuildProjectAsync(selection, BuildKind.Build);

    [RelayCommand]
    private Task RebuildProject(ProjectTreeNode? selection) => BuildProjectAsync(selection, BuildKind.Rebuild);

    [RelayCommand]
    private Task CleanProject(ProjectTreeNode? selection) => BuildProjectAsync(selection, BuildKind.Clean);

    /// <summary>The solution, else the startup project, else the explorer selection's project (asking if needed).</summary>
    private async Task BuildWorkspaceAsync(BuildKind kind)
    {
        var path = _explorer.SolutionBuildPath()
                   ?? StartupProjectPath
                   ?? (_explorer.SelectedNode is { } node ? ResolveProject(node) : await ChooseStartupProjectAsync(null));
        if (path is not null)
            await BuildAsync(path, kind);
    }

    private async Task BuildProjectAsync(ProjectTreeNode? selection, BuildKind kind)
    {
        if (ResolveProject(selection ?? _explorer.SelectedNode) is { } projectPath)
            await BuildAsync(projectPath, kind);
    }

    /// <summary>
    /// Claude's build (the MCP build tool): what Build builds, except that it never asks which project and leaves
    /// unsaved files alone (the user's half-typed edits aren't Claude's to save). Null when a build or run is already
    /// going, or there's nothing to build.
    /// </summary>
    public async Task<BuildOutcome?> BuildForAgentAsync()
    {
        if (IsBusy || (_explorer.SolutionBuildPath() ?? StartupProjectPath) is not { } path)
            return null;
        var before = LastBuild;
        await BuildAsync(path, BuildKind.Build, save: false);
        return ReferenceEquals(LastBuild, before) ? null : LastBuild;
    }

    private async Task BuildAsync(string path, BuildKind kind = BuildKind.Build, bool save = true)
    {
        // Like other IDEs: save everything before building (a clean doesn't read the sources).
        if (IsBusy || save && kind != BuildKind.Clean && !await _saver.SaveAllAsync())
            return;

        var configuration = Configuration;
        var (doing, done) = kind switch
        {
            BuildKind.Rebuild => ("Rebuilding", "Rebuild"),
            BuildKind.Clean => ("Cleaning", "Clean"),
            _ => ("Building", "Build")
        };

        BeginBuildOutput($"{doing} {Path.GetFileName(path)} ({configuration})");
        IsBusy = true;
        try
        {
            await BuildWithNoticeAsync(() => kind switch
            {
                BuildKind.Rebuild => _projectRunner.RebuildAsync(path, configuration),
                BuildKind.Clean => _projectRunner.CleanAsync(path, configuration),
                _ => _projectRunner.BuildAsync(path, configuration)
            }, done);
        }
        catch (Exception ex)
        {
            AppendBuildOutput($"{done} failed: {ex}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ------------------------------------------------------------------ run

    [RelayCommand]
    private async Task RunProjectAsync(ProjectTreeNode? selection)
    {
        if (IsBusy || IsRunning || await ChooseStartupProjectAsync(selection) is not { } projectPath)
            return;

        if (await TryDeployToAndroidAsync(projectPath, fromDebug: false))
            return;

        if (!await _saver.SaveAllAsync())   // like other IDEs: save everything before building
            return;

        var configuration = Configuration;
        _messenger.Send(new RunSessionChangedMessage(IsRunning: true));   // before the build shows the Output
        var keepOutput = true;   // a failed build, start or run leaves its output in view
        BeginBuildOutput($"Building {Path.GetFileName(projectPath)} ({configuration}) before running");
        IsBusy = true;

        try
        {
            var buildExitCode = await BuildWithNoticeAsync(() => _projectRunner.BuildAsync(projectPath, configuration));
            if (buildExitCode != 0)
            {
                AppendBuildOutput($"Run cancelled because the build failed with exit code {buildExitCode}.");
                return;
            }

            // The built program itself, in the Run panel's terminal (a real console: input, colours), as the debugger
            // runs it. One process, so Stop ends the program (not just a dotnet run in front of it).
            var (programPath, workingDirectory) = await Task.Run(() => ResolveProgram(projectPath, configuration));
            var name = Path.GetFileNameWithoutExtension(programPath);
            IsRunning = true;
            ShowStatus($"Running {name} ({configuration}).");
            var hooks = _liveTree.Prepare(projectPath, programPath, codeChanges: _codeReload.WantsFor(configuration));
            // C# hot reload: its session starts from the code now, which is what was just built.
            if (hooks.ContainsKey(Services.Running.CSharpHotReloadProtocol.ModifiableAssembliesVariable))
                _codeReload.Start();
            var profile = LaunchProfileFor(projectPath);
            var run = await RunInTerminalAsync(
                new TerminalLaunch(
                    profile?.WorkingDirectoryOr(Path.GetDirectoryName(projectPath)!, workingDirectory) ?? workingDirectory,
                    [DotNetRuntimes.DotNetPath() ?? "dotnet", programPath, .. profile?.Arguments ?? []],
                    WithProfileEnvironment(profile, hooks), name),
                $"{name} ({configuration})");
            var exitCode = run.Started.Result is null ? null : run.Exited.Result;
            var ending = _runStopRequested ? $"{name} stopped."
                : exitCode is null ? $"{name} couldn't be started."
                : exitCode == 0 ? $"{name} exited." : $"{name} exited with code {exitCode}.";
            ShowStatus(ending);
            keepOutput = exitCode is null || (exitCode != 0 && !_runStopRequested);
            AppendRunEnding(run, ending, failed: keepOutput);
        }
        catch (Exception ex)
        {
            ShowStatus($"Run failed: {ex.Message}");
        }
        finally
        {
            _liveTree.End();
            _codeReload.End();
            IsRunning = false;
            _runStopRequested = false;
            IsBusy = false;
            _messenger.Send(new RunSessionChangedMessage(IsRunning: false, keepOutput));
        }
    }


    /// <summary>
    /// Runs a build, telling the rest of the app (the previews) when it starts and finishes, and putting its errors
    /// and warnings in the Problems list (shown when the build failed).
    /// </summary>
    private async Task<int> BuildWithNoticeAsync(Func<Task<int>> build, string what = "Build")
    {
        _messenger.Send(new BuildStartedMessage());
        PerfTimeline.Begin(PerfTimeline.Build, what);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var exitCode = -1;
        try
        {
            exitCode = await build();
            return exitCode;
        }
        finally
        {
            PerfTimeline.Mark(PerfTimeline.Build, "finished", exitCode == 0 ? "succeeded" : $"failed ({exitCode})");
            // "Build completed at ... and took ... seconds".
            var outcome = exitCode == 0 ? "succeeded" : $"failed with exit code {exitCode}";
            AppendBuildOutput($"{what} {outcome} at {DateTime.Now:HH:mm:ss} and took {clock.Elapsed.TotalSeconds:0.0} s.");
            _messenger.Send(new BuildFinishedMessage(exitCode == 0));
            PublishBuildProblems(exitCode, what);
        }
    }

    /// <summary>The raw lines of the build going on (every thread), for the parser once it's done.</summary>
    private readonly List<string> _buildLines = [];

    private void PublishBuildProblems(int exitCode, string what)
    {
        string[] lines;
        lock (_buildLines)
            lines = [.. _buildLines];
        var diagnostics = BuildOutputParser.Parse(lines);
        _messenger.Send(new BuildProblemsMessage(diagnostics));

        var errors = diagnostics.Count(d => d.IsError);
        var warnings = diagnostics.Count - errors;
        LastBuild = new BuildOutcome(DateTime.Now, what, exitCode == 0, errors, warnings);
        ShowStatus(exitCode == 0
            ? warnings > 0 ? $"{what} succeeded with {warnings} warning{(warnings == 1 ? "" : "s")}." : $"{what} succeeded."
            : errors > 0 ? $"{what} failed: {errors} error{(errors == 1 ? "" : "s")}, {warnings} warning{(warnings == 1 ? "" : "s")}." : $"{what} failed.");
        if (errors > 0)
            _messenger.Send(new ShowToolTabMessage(ToolTab.Problems));
    }

    /// <summary>Nothing built any more (a Clean, or the workspace closed): no build problems either.</summary>
    private void ClearBuildProblems() => _messenger.Send(new BuildProblemsMessage([]));

    /// <summary>Double-click on an Output line that is an error or warning: open the file at its line.</summary>
    [RelayCommand]
    private void OpenOutputLine(string? line)
    {
        if (line is null || BuildOutputParser.TryParseLine(line) is not { HasLocation: true } diagnostic)
            return;
        _messenger.Send(new NavigateToProblemMessage(new ProblemItem(diagnostic.Path, diagnostic.Severity, diagnostic.Line,
            diagnostic.Column, diagnostic.Message, ProblemSource.Build, diagnostic.Code, diagnostic.Project)));
    }

    /// <summary>Stops the debug session if there is one, otherwise the running process.</summary>
    [RelayCommand]
    public void StopRunningProject()
    {
        if (_debugSession is { } session)
        {
            StopDebugSessionAsync(session).Forget();
            return;
        }

        if (!IsRunning)
            return;

        if (_emulatorBoot is { } boot)
        {
            boot.Cancel();   // still waiting for an emulator to start: nothing is running yet
            return;
        }

        _runStopRequested = true;
        _runTerminal.Stop();
    }

    // --------------------------------------------------------------- output

    private void BeginBuildOutput(string message)
    {
        BuildOutput.Clear();
        lock (_buildLines)
            _buildLines.Clear();
        _messenger.Send(new ShowToolTabMessage(ToolTab.Output));
        AppendBuildOutput(message);
    }

    /// <summary>Start a program in the Run panel (shown first, so it starts at once); the run, once it has ended.</summary>
    private async Task<TerminalRun> RunInTerminalAsync(TerminalLaunch launch, string title)
    {
        _messenger.Send(new ShowToolTabMessage(ToolTab.Run));
        var run = _runTerminal.Start(launch, title);
        if (await run.Started is not null)
            await run.Exited;
        return run;
    }

    // How much of a failed program's terminal is copied to the Output: the end, where the error is.
    private const int TranscriptLinesKept = 200;

    /// <summary>
    /// The Run panel closes when the program ends, so the Output says how it ended; when it failed, what the program
    /// printed (the end of it) comes first, so an unhandled exception's message and stack are still there to read.
    /// </summary>
    private void AppendRunEnding(TerminalRun run, string ending, bool failed)
    {
        if (failed && run.Transcript.Count > 0)
        {
            var lines = run.Transcript;
            AppendBuildOutput("");
            AppendBuildOutput(lines.Count > TranscriptLinesKept
                ? $"The program's output (last {TranscriptLinesKept} of {lines.Count} lines):"
                : "The program's output:");
            foreach (var line in lines.Skip(Math.Max(0, lines.Count - TranscriptLinesKept)))
                AppendBuildOutput(line);
            AppendBuildOutput("");
        }
        AppendBuildOutput(ending);
    }

    /// <summary>
    /// Start a program in the Run panel for the debugger (runInTerminal); its process id once it's running. The panel
    /// closes with the debug session, so if the program fails on its own, what it printed goes to the Debug Console.
    /// </summary>
    private Task<int?> StartInTerminalAsync(TerminalLaunch launch, string title)
    {
        _messenger.Send(new ShowToolTabMessage(ToolTab.Run));
        var run = _runTerminal.Start(launch, title);
        run.Exited.ContinueWith(exited =>
        {
            if (exited.Result is not (null or 0) && !_debugStopRequested && run.Transcript.Count > 0)
            {
                AppendConsoleOutput($"The program exited with code {exited.Result}. Its output:");
                foreach (var line in run.Transcript.Skip(Math.Max(0, run.Transcript.Count - TranscriptLinesKept)))
                    AppendConsoleOutput(line);
            }
        }, TaskScheduler.Default);
        return run.Started;
    }

    private void ShowBuildMessage(string message) => BeginBuildOutput(message);

    private void AppendBuildOutput(string message)
    {
        if (Dispatcher.UIThread.CheckAccess())
            BuildOutput.Add(message);
        else
            Dispatcher.UIThread.Post(() => BuildOutput.Add(message));
    }

    private void AppendConsoleOutput(string message)
    {
        if (Dispatcher.UIThread.CheckAccess())
            ConsoleOutput.Add(message);
        else
            Dispatcher.UIThread.Post(() => ConsoleOutput.Add(message));
    }

    private void AppendProcessOutput(string message, bool isRun)
    {
        if (isRun)
        {
            AppendConsoleOutput(message);
            return;
        }

        lock (_buildLines)
            _buildLines.Add(message);
        AppendBuildOutput(message);
    }

    public void Dispose()
    {
        _devicePolling?.Cancel();
        _adbShutdown?.Cancel();
        _ownedAdbServer?.KillServer();   // the adb server the device list started (Android Studio stops its own too)
        _ownedAdbServer = null;
        _debugSession?.Dispose();
        _debugSession = null;
        _projectRunner.Dispose();
    }
}
