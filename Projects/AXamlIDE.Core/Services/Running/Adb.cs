using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Models;

namespace AXamlIDE.Services.Running;

/// <summary>
/// The Android Debug Bridge (the SDK's adb): which phones and emulators are connected, and the few questions the
/// Run session asks a device (is the app running, stop it).
/// </summary>
public sealed class Adb(string adbPath)
{
    public string Path { get; } = adbPath;

    /// <summary>The connected devices (<c>adb devices -l</c>); empty if adb couldn't be run.</summary>
    public async Task<IReadOnlyList<AndroidDevice>> ListDevicesAsync(CancellationToken cancellation = default)
        => await RunAsync(["devices", "-l"], cancellation) is { } output ? ParseDevices(output) : [];

    /// <summary>The app's process id on the device, or null while it isn't running (<c>pidof</c>).</summary>
    public async Task<int?> ProcessIdAsync(string serial, string applicationId, CancellationToken cancellation = default)
    {
        var output = await RunAsync(["-s", serial, "shell", "pidof", applicationId], cancellation);
        // pidof lists every matching process; the app's main process is the only one with exactly its package name.
        var first = output?.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var id, ..] ? id : null;
        return int.TryParse(first, out var pid) ? pid : null;
    }

    /// <summary>Stop the app on the device, as the Stop button does (<c>am force-stop</c>).</summary>
    public Task ForceStopAsync(string serial, string applicationId)
        => RunAsync(["-s", serial, "shell", "am", "force-stop", applicationId], CancellationToken.None);

    /// <summary>
    /// The devices in <c>adb devices -l</c> output:
    /// <code>
    /// List of devices attached
    /// R58M12ABC      device usb:1-2 product:beyond1 model:SM_G973F device:beyond1 transport_id:3
    /// emulator-5554  offline
    /// 0123456789     no permissions (missing udev rules? user is in the plugdev group); see [http://...]
    /// </code>
    /// </summary>
    public static IReadOnlyList<AndroidDevice> ParseDevices(string output)
    {
        var devices = new List<AndroidDevice>();
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.Ordinal) || line.StartsWith('*'))
                continue;   // the heading, and "* daemon started successfully" when adb had to start its server

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                continue;

            var state = parts[1] == "no" && parts.Length > 2 && parts[2] == "permissions" ? "no permissions" : parts[1];
            string? model = null;
            foreach (var part in parts)
                if (part.StartsWith("model:", StringComparison.Ordinal))
                    model = part["model:".Length..].Replace('_', ' ');
            devices.Add(new AndroidDevice(parts[0], model, state));
        }
        return devices;
    }

    /// <summary>adb's standard output, or null if it couldn't be started or failed.</summary>
    private async Task<string?> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellation)
    {
        var start = new ProcessStartInfo(Path)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return null;
            var output = process.StandardOutput.ReadToEndAsync(cancellation);
            _ = process.StandardError.ReadToEndAsync(cancellation);
            try
            {
                await process.WaitForExitAsync(cancellation);
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                throw;
            }
            return process.ExitCode == 0 ? await output : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Debug.WriteLine($"adb {string.Join(' ', arguments)} failed: {ex.Message}");
            return null;
        }
    }
}
