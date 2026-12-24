using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Models;

namespace AXamlIDE.Services.Running;

/// <summary>How to start an emulator.</summary>
public enum EmulatorBoot
{
    /// <summary>From its quick-boot snapshot when it has one (a few seconds), else a full start.</summary>
    Quick,

    /// <summary>A full start, ignoring the snapshot (for when the snapshot is broken).</summary>
    Cold,

    /// <summary>Back to a new device: its data (installed apps, settings) is erased first.</summary>
    WipeData
}

/// <summary>Starting or waiting for an emulator failed; the message says why, for the Output panel.</summary>
public sealed class EmulatorException(string message) : Exception(message);

/// <summary>
/// The SDK's emulator: the virtual devices (AVDs) on this machine, which of them are running, starting one, and waiting
/// until it has finished starting.
/// The AVDs are the folders Android Studio and avdmanager make (~/.android/avd/NAME.ini and NAME.avd/config.ini), read
/// directly so listing them costs no process. A running emulator leaves a note in the emulator's "running" folder
/// (its AVD and port), which tells which picker entry an "emulator-5554" in adb's list is.
/// </summary>
public sealed class AndroidEmulator(string emulatorPath, string sdkDirectory)
{
    /// <summary>How long a start may take before Run gives up: a first, full start of a big image takes minutes.</summary>
    private static readonly TimeSpan BootTimeout = TimeSpan.FromMinutes(6);

    public string Path { get; } = emulatorPath;

    /// <summary>The emulator of this SDK, or null when its emulator package isn't installed.</summary>
    public static AndroidEmulator? For(AndroidSdk sdk)
        => sdk.EmulatorPath is { } path ? new AndroidEmulator(path, sdk.SdkDirectory) : null;

    // ---------------------------------------------------------------- the AVDs

    /// <summary>
    /// The folder the AVDs are in: ANDROID_AVD_HOME, else "avd" in ANDROID_USER_HOME (or the older
    /// ANDROID_EMULATOR_HOME), else ~/.android/avd. The same order the emulator itself uses.
    /// </summary>
    public static string AvdHome()
    {
        if (Environment.GetEnvironmentVariable("ANDROID_AVD_HOME") is { Length: > 0 } avdHome)
            return avdHome;
        foreach (var variable in new[] { "ANDROID_USER_HOME", "ANDROID_EMULATOR_HOME" })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } userHome)
                return System.IO.Path.Combine(userHome, "avd");
        return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android", "avd");
    }

    /// <summary>Every AVD in <paramref name="avdHome"/> (default <see cref="AvdHome"/>), by name.</summary>
    public static IReadOnlyList<AndroidVirtualDevice> ListVirtualDevices(string? avdHome = null)
    {
        avdHome ??= AvdHome();
        try
        {
            if (!Directory.Exists(avdHome))
                return [];
            return Directory.GetFiles(avdHome, "*.ini")
                .Select(ReadVirtualDevice)
                .OfType<AndroidVirtualDevice>()
                .OrderBy(device => device.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The AVD an NAME.ini describes: it points at the AVD's folder (<c>path=</c>), whose config.ini has the rest. Null
    /// when the folder is gone (the AVD was deleted by hand).
    /// </summary>
    internal static AndroidVirtualDevice? ReadVirtualDevice(string iniPath)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(iniPath);
        var pointer = ReadIni(iniPath);
        var avdHome = System.IO.Path.GetDirectoryName(iniPath)!;
        var folder = new[]
            {
                pointer.GetValueOrDefault("path"),
                // path.rel is relative to the folder above the avd folder (~/.android).
                pointer.GetValueOrDefault("path.rel") is { } relative ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(avdHome) ?? avdHome, relative) : null,
                System.IO.Path.Combine(avdHome, name + ".avd")
            }
            .FirstOrDefault(candidate => candidate is not null && Directory.Exists(candidate));
        if (folder is null)
            return null;

        var config = ReadIni(System.IO.Path.Combine(folder, "config.ini"));
        var displayName = config.GetValueOrDefault("avd.ini.displayname") is { Length: > 0 } shown ? shown : name.Replace('_', ' ');
        var screen = config.GetValueOrDefault("hw.lcd.width") is { } width && config.GetValueOrDefault("hw.lcd.height") is { } height
            ? $"{width} × {height}"
            : null;
        return new AndroidVirtualDevice(name, displayName,
            ApiLevel(pointer.GetValueOrDefault("target"), config.GetValueOrDefault("image.sysdir.1")),
            NullIfEmpty(config.GetValueOrDefault("tag.display")),
            NullIfEmpty(config.GetValueOrDefault("abi.type")),
            NullIfEmpty(config.GetValueOrDefault("hw.device.name")),
            screen, folder);
    }

    /// <summary>
    /// The API level from the AVD's target ("android-36") or its system image's folder
    /// ("system-images/android-36/google_apis/x86_64/").
    /// </summary>
    internal static string? ApiLevel(string? target, string? imageFolder)
    {
        if (target is not null && target.StartsWith("android-", StringComparison.Ordinal))
            return target["android-".Length..];
        var part = imageFolder?.Split('/', '\\').FirstOrDefault(p => p.StartsWith("android-", StringComparison.Ordinal));
        return part?["android-".Length..];
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>The key=value lines of an AVD's .ini file (spaces around '=' are allowed); empty if it can't be read.</summary>
    internal static Dictionary<string, string> ReadIni(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path))
                return values;
            foreach (var line in File.ReadLines(path))
            {
                var equals = line.IndexOf('=');
                if (equals <= 0 || line.TrimStart().StartsWith('#'))
                    continue;
                values[line[..equals].Trim()] = line[(equals + 1)..].Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return values;
    }

    /// <summary>
    /// The AVD name for a display name: "Pixel 7 API 36" becomes "Pixel_7_API_36". AVD names may only have letters,
    /// digits, '.', '_' and '-'; anything else becomes '_'.
    /// </summary>
    public static string ToAvdName(string displayName)
    {
        var name = new System.Text.StringBuilder();
        foreach (var c in displayName.Trim())
            name.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_');
        return name.ToString();
    }

    // ---------------------------------------------------------------- running emulators

    /// <summary>
    /// The folder running emulators announce themselves in (pid_NNN.ini, with the AVD's name and its adb serial port).
    /// </summary>
    private static string RunningFolder()
    {
        if (OperatingSystem.IsWindows())
            return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp", "avd", "running");
        if (OperatingSystem.IsMacOS())
            return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches", "TemporaryItems", "avd", "running");
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } xdg
            ? xdg
            : System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"android-{Environment.UserName}");
        return System.IO.Path.Combine(runtime, "avd", "running");
    }

    /// <summary>
    /// The running emulators, as adb serial ("emulator-5554") to AVD name, from the notes they leave. Notes left by an
    /// emulator that crashed (its process is gone) are skipped.
    /// </summary>
    public static IReadOnlyDictionary<string, string> RunningVirtualDevices()
    {
        var running = new Dictionary<string, string>(StringComparer.Ordinal);
        var folder = RunningFolder();
        try
        {
            if (!Directory.Exists(folder))
                return running;
            foreach (var note in Directory.GetFiles(folder, "pid_*.ini"))
            {
                var pidText = System.IO.Path.GetFileNameWithoutExtension(note)["pid_".Length..];
                if (!int.TryParse(pidText, out var pid) || !IsProcessAlive(pid))
                    continue;
                var values = ReadIni(note);
                if (values.GetValueOrDefault("avd.name") is { Length: > 0 } avd && values.GetValueOrDefault("port.serial") is { Length: > 0 } port)
                    running[$"emulator-{port}"] = avd;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return running;
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- starting

    /// <summary>
    /// Start the AVD in its own window. It's left running when the IDE closes (it's slow to start, and other tools use
    /// it too), so it's started apart from the IDE: in its own session on Linux and macOS, so neither a terminal's
    /// Ctrl+C nor stopping the IDE takes it down. Its output goes to a log file, for saying why it stopped if it does.
    /// </summary>
    public StartedEmulator Start(AndroidVirtualDevice device, EmulatorBoot boot)
    {
        var arguments = new List<string> { "-avd", device.Name };
        if (boot == EmulatorBoot.Cold)
            arguments.Add("-no-snapshot-load");
        else if (boot == EmulatorBoot.WipeData)
            arguments.Add("-wipe-data");

        var log = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"axamlide-emulator-{device.Name}.log");
        ProcessStartInfo start;
        if (OperatingSystem.IsWindows())
        {
            start = new ProcessStartInfo(Path) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            log = "";
        }
        else
        {
            // sh replaces itself with the emulator (exec), after pointing its output at the log; setsid (where there
            // is one) gives it a session of its own first. The process started is then the emulator itself.
            var setsid = new[] { "/usr/bin/setsid", "/bin/setsid" }.FirstOrDefault(File.Exists);
            start = new ProcessStartInfo(setsid ?? "/bin/sh") { UseShellExecute = false };
            if (setsid is not null)
                start.ArgumentList.Add("/bin/sh");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("exec \"$0\" \"$@\" > \"$AXAMLIDE_EMULATOR_LOG\" 2>&1 < /dev/null");
            start.ArgumentList.Add(Path);
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            start.Environment["AXAMLIDE_EMULATOR_LOG"] = log;
        }
        start.WorkingDirectory = System.IO.Path.GetDirectoryName(Path)!;
        start.Environment["ANDROID_HOME"] = sdkDirectory;
        start.Environment["ANDROID_SDK_ROOT"] = sdkDirectory;

        try
        {
            var process = Process.Start(start) ?? throw new EmulatorException($"The emulator for {device.DisplayName} didn't start.");
            return new StartedEmulator(device, process, log);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new EmulatorException($"The emulator for {device.DisplayName} couldn't be started: {ex.Message}");
        }
    }

    /// <summary>
    /// Wait until the AVD is running and Android has finished starting on it (so an app can be installed), and return
    /// its adb serial. <paramref name="started"/> is the emulator if it was just started here, to notice it closing
    /// early (no hardware acceleration, broken image...); null to wait for one started elsewhere. <paramref name="serial"/>
    /// is its adb serial when that's already known.
    /// </summary>
    public static async Task<string> WaitUntilBootedAsync(Adb adb, AndroidVirtualDevice device, StartedEmulator? started,
        string? serial, Action<string> progress, CancellationToken cancellation)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (started is { HasExited: true })
                throw new EmulatorException(started.WhyItStopped());
            if (stopwatch.Elapsed > BootTimeout)
                throw new EmulatorException($"{device.DisplayName} didn't finish starting within {BootTimeout.TotalMinutes:0} minutes.");

            if (serial is null)
            {
                serial = RunningVirtualDevices().FirstOrDefault(pair => pair.Value == device.Name).Key;
                if (serial is not null)
                    progress($"{device.DisplayName} is running as {serial}; waiting for Android to finish starting...");
            }
            else if (await adb.IsBootCompletedAsync(serial, cancellation))
                return serial;

            await Task.Delay(TimeSpan.FromSeconds(1), cancellation);
        }
    }
}

/// <summary>An emulator started by <see cref="AndroidEmulator.Start"/>: its process, and the log of its output.</summary>
public sealed class StartedEmulator(AndroidVirtualDevice device, Process process, string logPath)
{
    public AndroidVirtualDevice Device { get; } = device;

    public bool HasExited
    {
        get
        {
            try
            {
                return process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Why the emulator closed during its start, for the Output panel: its exit code, and the error lines of its log
    /// (or the end of it when nothing says ERROR or FATAL).
    /// </summary>
    public string WhyItStopped()
    {
        var code = HasExited ? $" (exit code {process.ExitCode})" : "";
        var message = $"The emulator for {Device.DisplayName} closed while starting{code}.";
        var lines = ReadLog();
        if (lines.Count == 0)
            return message;
        var errors = lines.Where(line => line.Contains("ERROR", StringComparison.Ordinal) || line.Contains("FATAL", StringComparison.Ordinal)).ToList();
        var shown = (errors.Count > 0 ? errors : lines).TakeLast(8);
        return message + Environment.NewLine + string.Join(Environment.NewLine, shown);
    }

    private List<string> ReadLog()
    {
        try
        {
            return logPath.Length > 0 && File.Exists(logPath)
                ? File.ReadAllLines(logPath).Where(line => line.Trim().Length > 0).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
