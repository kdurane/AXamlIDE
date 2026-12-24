using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Models;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Running;
using AXamlIDE.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AXamlIDE.ViewModels;

/// <summary>Where an emulator is: off, starting, or up with Android ready.</summary>
public enum EmulatorState { Stopped, Starting, Running }

/// <summary>A row of the Android Emulators window: one AVD and whether it's running.</summary>
/// <param name="device">The AVD.</param>
/// <param name="owner">The window's view model, whose commands the row's buttons and menu use.</param>
public sealed partial class AndroidEmulatorRow(AndroidVirtualDevice device, AndroidEmulatorsViewModel owner) : ObservableObject
{
    public AndroidVirtualDevice Device { get; } = device;

    public AndroidEmulatorsViewModel Owner { get; } = owner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText), nameof(IsStopped), nameof(IsRunning))]
    public partial EmulatorState State { get; set; }

    /// <summary>adb's serial while it's running ("emulator-5554"), else null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    public partial string? Serial { get; set; }

    public bool IsStopped => State == EmulatorState.Stopped;

    /// <summary>Starting or running: it can be closed.</summary>
    public bool IsRunning => State != EmulatorState.Stopped;

    public string StateText => State switch
    {
        EmulatorState.Running => $"Running ({Serial})",
        EmulatorState.Starting => "Starting...",
        _ => "Stopped"
    };
}

/// <summary>
/// The Android Emulators window (Tools > Android Emulators..., or the button by the device picker): the virtual
/// devices on this machine, and starting or closing them without deploying anything. Kept up to date every couple of
/// seconds while it's open, so an emulator started or closed elsewhere shows too.
/// New emulators are made in Android Studio's Device Manager or with avdmanager; this lists what they made.
/// </summary>
public sealed partial class AndroidEmulatorsViewModel : ObservableObject
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);
    private readonly IDialogService _dialogs;
    private readonly Func<Adb, Task> _noteAdbServer;
    private readonly Action<bool> _inUse;
    private readonly Dictionary<string, StartedEmulator> _started = new(StringComparer.Ordinal);
    private readonly HashSet<string> _booted = new(StringComparer.Ordinal);   // serials Android finished starting on
    private CancellationTokenSource? _refreshing;
    private AndroidSdk? _sdk;
    private Adb? _adb;

    /// <param name="dialogs">For the wipe confirmation and opening folders.</param>
    /// <param name="noteAdbServer">Called before the first adb command, so the IDE knows whether it started adb's server.</param>
    /// <param name="inUse">Told when the window opens (true) and closes (false), so adb's server stays up meanwhile.</param>
    public AndroidEmulatorsViewModel(IDialogService dialogs, Func<Adb, Task> noteAdbServer, Action<bool> inUse)
    {
        _dialogs = dialogs;
        _noteAdbServer = noteAdbServer;
        _inUse = inUse;
        AvdFolder = AndroidEmulator.AvdHome();
    }

    public ObservableCollection<AndroidEmulatorRow> Emulators { get; } = [];

    /// <summary>Why the list is empty (no SDK, no emulator package, no AVDs), or null when it isn't.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; set; }

    public bool HasMessage => Message is not null;

    /// <summary>The last thing that happened ("Starting Pixel 7...", or why it didn't start).</summary>
    [ObservableProperty] public partial string Status { get; set; } = "";

    [ObservableProperty] public partial bool StatusIsError { get; set; }

    /// <summary>The SDK's command-line tools are installed, so emulators can be made, edited and deleted here.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NewEmulatorCommand))]
    public partial bool CanCreate { get; set; }

    /// <summary>Where the AVDs are (~/.android/avd).</summary>
    public string AvdFolder { get; }

    /// <summary>The window opened: list the emulators and keep the list up to date until <see cref="Deactivate"/>.</summary>
    public void Activate()
    {
        if (_refreshing is not null || Avalonia.Controls.Design.IsDesignMode)
            return;   // the previewer shows the sample rows, not this machine's emulators
        _inUse(true);
        _refreshing = new CancellationTokenSource();
        RefreshLoopAsync(_refreshing.Token).Forget();
    }

    /// <summary>The window closed: stop following the emulators (they keep running).</summary>
    public void Deactivate()
    {
        if (_refreshing is null)
            return;
        _refreshing.Cancel();
        _refreshing = null;
        _inUse(false);
    }

    private async Task RefreshLoopAsync(CancellationToken cancellation)
    {
        _sdk = await Task.Run(AndroidSdk.Find);
        if (cancellation.IsCancellationRequested)
            return;
        if (_sdk is not null)
        {
            _adb = new Adb(_sdk.AdbPath);
            await _noteAdbServer(_adb);
        }

        using var timer = new PeriodicTimer(RefreshInterval);
        try
        {
            do
                await RefreshAsync(cancellation);
            while (await timer.WaitForNextTickAsync(cancellation));
        }
        catch (OperationCanceledException)
        {
        }
    }

    [RelayCommand]
    private Task Refresh() => RefreshAsync(CancellationToken.None);

    /// <summary>Read the AVDs and which are running, and update the rows in place (so the selection stays).</summary>
    private async Task RefreshAsync(CancellationToken cancellation)
    {
        if (_sdk is null || _adb is null)
        {
            Message = "No Android SDK was found. Install Android Studio (its SDK goes in ~/Android/Sdk), or set "
                      + "ANDROID_HOME to the SDK's folder.";
            Emulators.Clear();
            return;
        }
        CanCreate = AndroidSdkTools.For(_sdk) is not null;
        if (_sdk.EmulatorPath is null)
        {
            Message = CanCreate
                ? "The Android SDK's emulator isn't installed yet. New Emulator... downloads it along with the system image."
                : "The Android SDK's emulator isn't installed. Add the \"Android Emulator\" and \"Android SDK Command-line "
                  + "Tools\" packages in Android Studio's SDK Manager.";
            Emulators.Clear();
            return;
        }

        var (avds, running) = await Task.Run(() => (AndroidEmulator.ListVirtualDevices(), AndroidEmulator.RunningVirtualDevices()), cancellation);
        var connected = (await _adb.ListDevicesAsync(cancellation)).ToDictionary(device => device.Serial, StringComparer.Ordinal);
        _booted.IntersectWith(connected.Keys);

        var rows = new List<AndroidEmulatorRow>();
        foreach (var avd in avds)
        {
            var row = Emulators.FirstOrDefault(r => r.Device == avd) ?? new AndroidEmulatorRow(avd, this);
            var serial = running.FirstOrDefault(pair => pair.Value == avd.Name).Key;
            ReportEarlyExit(avd, serial);
            row.Serial = serial;
            row.State = serial is null
                ? _started.ContainsKey(avd.Name) ? EmulatorState.Starting : EmulatorState.Stopped   // started here, not announced yet
                : await IsBootedAsync(serial, connected, cancellation) ? EmulatorState.Running
                : EmulatorState.Starting;
            rows.Add(row);
        }

        if (!rows.SequenceEqual(Emulators))
        {
            Emulators.Clear();
            foreach (var row in rows)
                Emulators.Add(row);
        }
        Message = avds.Count == 0
            ? CanCreate
                ? "There are no emulators yet. New Emulator... makes one."
                : "There are no emulators yet, and the Android SDK Command-line Tools (which make them) aren't installed: "
                  + "add them in Android Studio's SDK Manager, or make an emulator in its Device Manager."
            : null;
    }

    /// <summary>Android has finished starting on it (asked of adb until it has, then remembered while it runs).</summary>
    private async Task<bool> IsBootedAsync(string serial, Dictionary<string, AndroidDevice> connected, CancellationToken cancellation)
    {
        if (_booted.Contains(serial))
            return true;
        if (_adb is null || !connected.TryGetValue(serial, out var device) || !device.IsReady)
            return false;
        if (!await _adb.IsBootCompletedAsync(serial, cancellation))
            return false;
        _booted.Add(serial);
        return true;
    }

    /// <summary>An emulator started here closed before it ever ran: say why (from its log).</summary>
    private void ReportEarlyExit(AndroidVirtualDevice avd, string? serial)
    {
        if (!_started.TryGetValue(avd.Name, out var started))
            return;
        if (serial is not null)
            _started.Remove(avd.Name);   // it's up: from here on, closing it is normal
        else if (started.HasExited)
        {
            _started.Remove(avd.Name);
            ShowError(started.WhyItStopped());
        }
    }

    [RelayCommand]
    private void Start(AndroidEmulatorRow? row) => StartWith(row, EmulatorBoot.Quick);

    /// <summary>Start without the quick-boot snapshot: a full start, for when the snapshot misbehaves.</summary>
    [RelayCommand]
    private void ColdBoot(AndroidEmulatorRow? row) => StartWith(row, EmulatorBoot.Cold);

    /// <summary>Erase its data (apps, settings) and start it as new, after asking.</summary>
    [RelayCommand]
    private async Task WipeData(AndroidEmulatorRow? row)
    {
        if (row is not { IsStopped: true })
            return;
        var wipe = await _dialogs.ConfirmAsync("Wipe the emulator's data?",
            $"This erases everything on {row.Device.DisplayName} (installed apps, settings and files) and starts it as a new device.",
            "Wipe and Start");
        if (wipe)
            StartWith(row, EmulatorBoot.WipeData);
    }

    private void StartWith(AndroidEmulatorRow? row, EmulatorBoot boot)
    {
        if (row is not { IsStopped: true } || _sdk is null || AndroidEmulator.For(_sdk) is not { } emulator)
            return;
        try
        {
            _started[row.Device.Name] = emulator.Start(row.Device, boot);
            row.State = EmulatorState.Starting;
            StatusIsError = false;
            Status = boot == EmulatorBoot.Quick
                ? $"Starting {row.Device.DisplayName}..."
                : $"Starting {row.Device.DisplayName} ({(boot == EmulatorBoot.Cold ? "full start" : "wiped")})...";
        }
        catch (EmulatorException ex)
        {
            ShowError(ex.Message);
        }
    }

    /// <summary>Close the emulator (it saves its quick-boot snapshot first, as its own window's close does).</summary>
    [RelayCommand]
    private async Task Stop(AndroidEmulatorRow? row)
    {
        if (row is not { IsRunning: true, Serial: { } serial } || _adb is null)
            return;
        StatusIsError = false;
        Status = $"Closing {row.Device.DisplayName}...";
        await _adb.KillEmulatorAsync(serial);
    }

    // ---------------------------------------------------------------- new, edit, delete

    /// <summary>New Emulator...: choose hardware, system image (downloaded if need be) and settings.</summary>
    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task NewEmulator()
    {
        if (_sdk is null || AndroidSdkTools.For(_sdk) is not { } tools)
            return;
        var existing = AndroidEmulator.ListVirtualDevices().Select(avd => avd.Name);
        if (await _dialogs.NewEmulatorAsync(new NewEmulatorViewModel(tools, existing)) is not { } created)
            return;
        StatusIsError = false;
        Status = $"Created {created.Replace('_', ' ')}. Start it here, or pick it in the device list and Run.";
        await RefreshAsync(CancellationToken.None);
    }

    /// <summary>Edit Settings...: memory, storage, graphics and every other config.ini property (while it's stopped).</summary>
    [RelayCommand]
    private async Task EditSettings(AndroidEmulatorRow? row)
    {
        if (row is not { IsStopped: true })
            return;
        if (await _dialogs.EditEmulatorSettingsAsync(new EmulatorSettingsViewModel(row.Device)))
        {
            StatusIsError = false;
            Status = $"Saved the settings of {row.Device.DisplayName}; they apply when it next starts.";
            await RefreshAsync(CancellationToken.None);
        }
    }

    /// <summary>Delete...: the emulator and everything on it, after asking.</summary>
    [RelayCommand]
    private async Task Delete(AndroidEmulatorRow? row)
    {
        if (row is not { IsStopped: true } || _sdk is null || AndroidSdkTools.For(_sdk) is not { } tools)
            return;
        var delete = await _dialogs.ConfirmAsync("Delete the emulator?",
            $"This deletes {row.Device.DisplayName} and everything on it (installed apps, settings and files). The system "
            + "image it uses stays downloaded.", "Delete");
        if (!delete)
            return;
        try
        {
            await tools.DeleteVirtualDeviceAsync(row.Device.Name);
            StatusIsError = false;
            Status = $"Deleted {row.Device.DisplayName}.";
        }
        catch (SdkToolException ex)
        {
            ShowError(ex.Message);
        }
        await RefreshAsync(CancellationToken.None);
    }

    [RelayCommand]
    private Task OpenFolder(AndroidEmulatorRow? row) => _dialogs.OpenContainingFolderAsync(row?.Device.Folder ?? AvdFolder);

    private void ShowError(string message)
    {
        StatusIsError = true;
        Status = message;
    }
}
