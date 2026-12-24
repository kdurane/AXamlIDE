using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Models;

namespace AXamlIDE.Services.Running;

/// <summary>
/// Everything Run can deploy to: what adb sees (phones, running emulators), plus the emulators on this machine that
/// aren't running, which Run starts first. Running emulators are matched to their AVDs so they show the AVD's name
/// rather than adb's "sdk gphone64 x86 64".
/// </summary>
/// <param name="adb">The SDK's adb.</param>
/// <param name="canStartEmulators">The SDK has its emulator: emulators that aren't running are listed too.</param>
public sealed class AndroidDeviceList(Adb adb, bool canStartEmulators)
{
    /// <summary>AVD names adb's console gave for emulators that left no "running" note, by serial (asked once each).</summary>
    private readonly Dictionary<string, string?> _askedNames = new(StringComparer.Ordinal);

    public async Task<IReadOnlyList<AndroidDevice>> ListAsync(CancellationToken cancellation = default)
    {
        var connected = await adb.ListDevicesAsync(cancellation);
        var (avds, running) = await Task.Run(() => (AndroidEmulator.ListVirtualDevices(), AndroidEmulator.RunningVirtualDevices()), cancellation);

        var names = new Dictionary<string, string>(running, StringComparer.Ordinal);
        foreach (var serial in _askedNames.Keys.Where(serial => connected.All(device => device.Serial != serial)).ToList())
            _askedNames.Remove(serial);
        foreach (var device in connected.Where(device => device.IsEmulator && device.IsReady && !names.ContainsKey(device.Serial)))
        {
            if (!_askedNames.TryGetValue(device.Serial, out var asked))
                _askedNames[device.Serial] = asked = await adb.AvdNameAsync(device.Serial, cancellation);
            if (asked is not null)
                names[device.Serial] = asked;
        }

        return Merge(connected, avds, names, canStartEmulators);
    }

    /// <summary>
    /// Phones first, then running emulators (with their AVD), then the AVDs that aren't running (when they can be
    /// started). An emulator that has started but isn't in adb's list yet is "starting".
    /// </summary>
    internal static IReadOnlyList<AndroidDevice> Merge(IReadOnlyList<AndroidDevice> connected,
        IReadOnlyList<AndroidVirtualDevice> avds, IReadOnlyDictionary<string, string> runningNames, bool canStartEmulators)
    {
        var avdsByName = avds.ToDictionary(avd => avd.Name, StringComparer.Ordinal);
        var devices = new List<AndroidDevice>();
        devices.AddRange(connected.Where(device => !device.IsEmulator));
        foreach (var emulator in connected.Where(device => device.IsEmulator))
        {
            var avd = runningNames.TryGetValue(emulator.Serial, out var name) ? avdsByName.GetValueOrDefault(name) : null;
            devices.Add(emulator with { VirtualDevice = avd });
        }
        // Started, but adb doesn't list it yet.
        foreach (var (serial, name) in runningNames.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            if (connected.All(device => device.Serial != serial) && avdsByName.TryGetValue(name, out var avd))
                devices.Add(new AndroidDevice(serial, null, AndroidDevice.Starting, avd));
        if (canStartEmulators)
        {
            var runningAvds = runningNames.Values.ToHashSet(StringComparer.Ordinal);
            devices.AddRange(avds.Where(avd => !runningAvds.Contains(avd.Name)).Select(AndroidDevice.Stopped));
        }
        return devices;
    }
}
