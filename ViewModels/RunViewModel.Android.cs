using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Debugging;
using AXamlIDE.Services.Running;
using AXamlIDE.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Android app projects (a net10.0-android head, as Avalonia's mobile template makes): Run and Debug deploy to the
/// device picked in the toolbar.
/// The build installs and starts the app; the Run panel then shows its log (adb logcat for its process) until it
/// closes, and Stop closes it on the device. There's no debugger for Android apps (they run on Mono, which SharpDbg
/// doesn't debug), so Debug deploys the same way.
/// The device list follows adb while an Android project is the startup project and the IDE is the active window, so a
/// phone plugged in shows up. Listing devices starts adb's background server; if that's the IDE's doing (it wasn't
/// already running) the IDE stops it again, as Android Studio does: at once when the startup project stops being an
/// Android app, after a few idle minutes in the background, and on exit. A server started elsewhere is left alone.
/// </summary>
public sealed partial class RunViewModel
{
    private static readonly TimeSpan DevicePollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan AdbIdleShutdownDelay = TimeSpan.FromMinutes(5);
    private CancellationTokenSource? _devicePolling;
    private CancellationTokenSource? _adbShutdown;
    private int _androidCheckGeneration;
    private bool _isWindowActive = true;
    private int _androidSessions;

    /// <summary>adb whose background server the IDE started (so stops when done); null if none, or not ours.</summary>
    private Adb? _ownedAdbServer;

    /// <summary>The phones and emulators adb sees (only kept up to date while <see cref="IsAndroidStartup"/>).</summary>
    public ObservableCollection<AndroidDevice> AndroidDevices { get; } = [];

    /// <summary>The device Run and Debug deploy to.</summary>
    [ObservableProperty] public partial AndroidDevice? AndroidDevice { get; set; }

    /// <summary>The startup project is an Android app: the toolbar shows the device picker.</summary>
    [ObservableProperty] public partial bool IsAndroidStartup { get; set; }

    /// <summary>What the empty device picker says: why there's nothing to pick.</summary>
    [ObservableProperty] public partial string AndroidDevicesPlaceholder { get; set; } = "No devices";

    partial void OnAndroidDeviceChanged(AndroidDevice? value) => OnPropertyChanged(nameof(StartOrStopToolTip));

    partial void OnIsAndroidStartupChanged(bool value)
    {
        OnPropertyChanged(nameof(StartOrStopToolTip));
        UpdateDevicePolling();
    }

    /// <summary>
    /// The main window was activated or went to the background: the device list is only kept up to date while it's
    /// active (a look at once on coming back, so a phone plugged in meanwhile shows up).
    /// </summary>
    public void SetWindowActive(bool isActive)
    {
        _isWindowActive = isActive;
        UpdateDevicePolling();
    }

    /// <summary>Start or stop following adb's devices, and stop adb's server once nothing here needs it.</summary>
    private void UpdateDevicePolling()
    {
        var poll = IsAndroidStartup && _isWindowActive && !Design.IsDesignMode;
        if (poll)
        {
            CancelAdbShutdown();
            if (_devicePolling is null)
            {
                _devicePolling = new CancellationTokenSource();
                PollAndroidDevicesAsync(_devicePolling.Token).Forget();
            }
            return;
        }

        _devicePolling?.Cancel();
        _devicePolling = null;
        ScheduleAdbShutdown();
    }

    /// <summary>
    /// Stops adb's server if the IDE started it and nothing uses it: no device list, no deploy or app log. At once if
    /// the startup project isn't an Android app any more; after a few minutes if the IDE is only in the background.
    /// </summary>
    private void ScheduleAdbShutdown()
    {
        CancelAdbShutdown();
        if (_ownedAdbServer is null || _devicePolling is not null || _androidSessions > 0)
            return;
        _adbShutdown = new CancellationTokenSource();
        ShutDownAdbAsync(IsAndroidStartup ? AdbIdleShutdownDelay : TimeSpan.Zero, _adbShutdown.Token).Forget();
    }

    private void CancelAdbShutdown()
    {
        _adbShutdown?.Cancel();
        _adbShutdown = null;
    }

    private async Task ShutDownAdbAsync(TimeSpan delay, CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(delay, cancellation);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (_ownedAdbServer is not { } adb || _devicePolling is not null || _androidSessions > 0)
            return;
        _ownedAdbServer = null;
        await adb.KillServerAsync();
    }

    /// <summary>Before an adb command: if its server isn't up, the command starts it, and the IDE stops it later.</summary>
    private async Task NoteAdbServerOwnerAsync(Adb adb)
    {
        if (_ownedAdbServer is null && !await Task.Run(Adb.IsServerRunning))
            _ownedAdbServer = adb;
    }

    /// <summary>The startup project changed: is it an Android app? (Evaluating it is off the UI thread.)</summary>
    private async void CheckAndroidStartup(StartupProjectItem? project)
    {
        var generation = ++_androidCheckGeneration;
        var isAndroid = project is not null
                        && await Task.Run(() => TryGetFacts(project.Path)) is { } facts
                        && AndroidDeploy.AndroidTargetFramework(facts.TargetFrameworks) is not null;
        if (generation == _androidCheckGeneration)
            IsAndroidStartup = isAndroid;
    }

    /// <summary>Lists adb's devices every few seconds until cancelled (another startup project, or none).</summary>
    private async Task PollAndroidDevicesAsync(CancellationToken cancellation)
    {
        var sdk = await Task.Run(AndroidSdk.Find);
        if (cancellation.IsCancellationRequested)
            return;
        if (sdk is null)
        {
            AndroidDevicesPlaceholder = "No Android SDK found";
            ShowDevices([]);
            return;
        }

        AndroidDevicesPlaceholder = "No devices";
        var adb = new Adb(sdk.AdbPath);
        await NoteAdbServerOwnerAsync(adb);
        if (cancellation.IsCancellationRequested)
            return;
        using var timer = new PeriodicTimer(DevicePollInterval);
        try
        {
            do
            {
                var devices = await adb.ListDevicesAsync(cancellation);
                if (!cancellation.IsCancellationRequested)
                    ShowDevices(devices);
            }
            while (await timer.WaitForNextTickAsync(cancellation));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Show this device list, keeping the chosen device if it's still there (else the first ready one).</summary>
    private void ShowDevices(System.Collections.Generic.IReadOnlyList<AndroidDevice> devices)
    {
        if (!devices.SequenceEqual(AndroidDevices))
        {
            var chosen = AndroidDevice?.Serial;
            AndroidDevices.Clear();
            foreach (var device in devices)
                AndroidDevices.Add(device);
            AndroidDevice = AndroidDevices.FirstOrDefault(device => device.Serial == chosen)
                            ?? AndroidDevices.FirstOrDefault(device => device.IsReady)
                            ?? AndroidDevices.FirstOrDefault();
        }
        else if (AndroidDevice is null && AndroidDevices.Count > 0)
            AndroidDevice = AndroidDevices.FirstOrDefault(device => device.IsReady) ?? AndroidDevices[0];
    }

    // ---------------------------------------------------------------- deploy

    /// <summary>
    /// Run and Debug: if the project is an Android app, deploy it to the chosen device (and say so by returning
    /// true); false for anything else, which runs on this machine as usual.
    /// </summary>
    private async Task<bool> TryDeployToAndroidAsync(string projectPath, bool fromDebug)
    {
        if (await Task.Run(() => TryGetFacts(projectPath)) is not { } facts
            || AndroidDeploy.AndroidTargetFramework(facts.TargetFrameworks) is not { } framework)
            return false;

        _androidSessions++;   // adb's server stays up meanwhile
        try
        {
            await DeployToAndroidAsync(projectPath, framework, facts.ApplicationId, fromDebug);
        }
        finally
        {
            _androidSessions--;
            if (_devicePolling is null)
                ScheduleAdbShutdown();
        }
        return true;
    }

    private async Task DeployToAndroidAsync(string projectPath, string framework, string? applicationId, bool fromDebug)
    {
        var name = Path.GetFileNameWithoutExtension(projectPath);
        if (await Task.Run(AndroidSdk.Find) is not { } sdk)
        {
            ShowBuildMessage($"Can't deploy {name}: no Android SDK was found. Install Android Studio (its SDK goes in "
                             + "~/Android/Sdk), or set ANDROID_HOME to the SDK's folder.");
            return;
        }

        var adb = new Adb(sdk.AdbPath);
        await NoteAdbServerOwnerAsync(adb);
        if (AndroidDevice is not { IsReady: true })
            ShowDevices(await adb.ListDevicesAsync());   // maybe plugged in since the last look
        if (AndroidDevice is not { } device)
        {
            ShowBuildMessage($"Can't deploy {name}: no Android device is connected. Plug in a phone with USB debugging "
                             + "turned on (Settings > Developer options), or start an emulator.");
            return;
        }
        if (!device.IsReady)
        {
            ShowBuildMessage($"Can't deploy {name} to {device.DisplayName}: adb reports it as \"{device.State}\".");
            return;
        }

        if (!await _saver.SaveAllAsync())   // like other IDEs: save everything before building
            return;

        var configuration = Configuration;
        _messenger.Send(new RunSessionChangedMessage(IsRunning: true));
        var keepOutput = true;
        BeginBuildOutput($"Deploying {name} ({configuration}) to {device.DisplayName}");
        if (fromDebug)
            AppendBuildOutput("Android apps can't be debugged here yet: deploying without the debugger.");
        IsBusy = true;
        try
        {
            var arguments = AndroidDeploy.CommandLine(projectPath, configuration, framework, device.Serial, sdk);
            var environment = AndroidDeploy.EnvironmentVariables(sdk);
            var exitCode = await BuildWithNoticeAsync(() => _projectRunner.DeployAsync(projectPath, arguments, environment), "Deploy");
            if (exitCode != 0 && BuildNeededAndroidWorkload() && await InstallAndroidWorkloadAsync(projectPath))
            {
                BeginBuildOutput($"Deploying {name} ({configuration}) to {device.DisplayName}");
                exitCode = await BuildWithNoticeAsync(() => _projectRunner.DeployAsync(projectPath, arguments, environment), "Deploy");
            }
            if (exitCode != 0)
                return;

            if (applicationId is null)
            {
                // Without the package name there's no telling which process is the app: deployed and started is all.
                ShowStatus($"{name} started on {device.DisplayName}.");
                keepOutput = false;
                return;
            }

            keepOutput = await ShowAndroidLogAsync(adb, device, applicationId, name);
        }
        catch (Exception ex)
        {
            ShowStatus($"Deploy failed: {ex.Message}");
        }
        finally
        {
            IsRunning = false;
            _runStopRequested = false;
            IsBusy = false;
            _messenger.Send(new RunSessionChangedMessage(IsRunning: false, keepOutput));
        }
    }

    /// <summary>
    /// While the app runs on the device: its log in the Run panel, the play button a stop button. Ends when the app
    /// closes (checked every couple of seconds) or Stop is pressed (which closes it on the device). Returns whether
    /// to keep the output in view (the app wasn't found running).
    /// </summary>
    private async Task<bool> ShowAndroidLogAsync(Adb adb, AndroidDevice device, string applicationId, string name)
    {
        IsRunning = true;
        int? processId = null;
        for (var attempt = 0; attempt < 20 && processId is null && !_runStopRequested; attempt++)
        {
            processId = await adb.ProcessIdAsync(device.Serial, applicationId);
            if (processId is null)
                await Task.Delay(500);
        }
        if (processId is not { } pid)
        {
            ShowStatus(_runStopRequested ? $"{name} stopped." : $"{name} was installed on {device.DisplayName} but isn't running: it may have closed at once.");
            if (_runStopRequested)
                await adb.ForceStopAsync(device.Serial, applicationId);
            return !_runStopRequested;
        }

        ShowStatus($"{name} running on {device.DisplayName}.");
        using var watching = new CancellationTokenSource();
        var watcher = StopLogWhenAppClosesAsync(adb, device.Serial, applicationId, pid, watching.Token);
        var title = $"{name} on {device.DisplayName}";
        await RunInTerminalAsync(new TerminalLaunch(Path.GetDirectoryName(adb.Path)!,
            [adb.Path, "-s", device.Serial, "logcat", $"--pid={pid}", "-v", "color"],
            new System.Collections.Generic.Dictionary<string, string?>(), title), title);
        await watching.CancelAsync();
        var appClosed = await watcher;

        if (_runStopRequested)
            await adb.ForceStopAsync(device.Serial, applicationId);
        var ending = _runStopRequested ? $"{name} stopped." : appClosed ? $"{name} closed on {device.DisplayName}." : $"{name}'s log ended.";
        ShowStatus(ending);
        AppendBuildOutput(ending);
        return false;
    }

    /// <summary>Ends the log (the Run panel's adb logcat) once the app's process is gone; true if that happened.</summary>
    private async Task<bool> StopLogWhenAppClosesAsync(Adb adb, string serial, string applicationId, int pid, CancellationToken cancellation)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            while (await timer.WaitForNextTickAsync(cancellation))
            {
                if (await adb.ProcessIdAsync(serial, applicationId, cancellation) == pid)
                    continue;
                _runTerminal.Stop();
                return true;
            }
        }
        catch (OperationCanceledException)
        {
        }
        return false;
    }

    /// <summary>The last build failed because the .NET Android workload isn't installed (NETSDK1147).</summary>
    private bool BuildNeededAndroidWorkload()
    {
        lock (_buildLines)
            return _buildLines.Any(AndroidDeploy.IsMissingWorkload);
    }

    /// <summary>Asks first (it changes the machine), then installs the workload; true once it's installed.</summary>
    private async Task<bool> InstallAndroidWorkloadAsync(string projectPath)
    {
        var install = await _dialogs.ConfirmAsync("Install the .NET Android workload?",
            "Building Android apps needs the .NET Android workload, which isn't installed. Install it now? This runs "
            + "\"dotnet workload restore\" for the project and can take a few minutes.",
            "Install");
        if (!install)
            return false;

        BeginBuildOutput("Installing the .NET Android workload (dotnet workload restore)");
        var exitCode = await _projectRunner.InstallAndroidWorkloadAsync(projectPath);
        if (exitCode != 0)
        {
            AppendBuildOutput($"Installing the workload failed with exit code {exitCode}.");
            return false;
        }
        _workspace.Host.Forget(projectPath);   // its evaluation predates the workload
        AppendBuildOutput("The .NET Android workload is installed.");
        return true;
    }

    private ProjectFacts? TryGetFacts(string projectPath)
    {
        try
        {
            return _workspace.Host.GetProjectFacts(projectPath);
        }
        catch (InvalidOperationException)
        {
            return null;   // MSBuild couldn't evaluate it
        }
    }
}
