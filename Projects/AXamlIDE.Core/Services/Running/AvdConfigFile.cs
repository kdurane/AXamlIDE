using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AXamlIDE.Services.Running;

/// <summary>
/// An emulator's config.ini (its hardware: RAM, storage, screen, GPU...), as key = value lines. Changing a value keeps
/// the file's order and its other lines; new keys go at the end.
/// </summary>
public sealed class AvdConfigFile
{
    private readonly string _path;
    private readonly List<string> _lines;

    private AvdConfigFile(string path, List<string> lines)
    {
        _path = path;
        _lines = lines;
    }

    /// <summary>The config.ini in an emulator's folder (empty if it has none yet).</summary>
    public static AvdConfigFile Load(string avdFolder)
    {
        var path = Path.Combine(avdFolder, "config.ini");
        return new AvdConfigFile(path, File.Exists(path) ? File.ReadAllLines(path).ToList() : []);
    }

    /// <summary>Every key and value, in the file's order.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Entries
        => _lines.Select(Split).OfType<KeyValuePair<string, string>>().ToList();

    public string? Get(string key)
        => _lines.Select(Split).FirstOrDefault(entry => entry?.Key == key)?.Value;

    /// <summary>Set a value (null removes the key).</summary>
    public void Set(string key, string? value)
    {
        var index = _lines.FindIndex(line => Split(line)?.Key == key);
        if (value is null)
        {
            if (index >= 0)
                _lines.RemoveAt(index);
        }
        else if (index >= 0)
            _lines[index] = $"{key}={value}";
        else
            _lines.Add($"{key}={value}");
    }

    public void Save() => File.WriteAllLines(_path, _lines);

    private static KeyValuePair<string, string>? Split(string line)
    {
        var equals = line.IndexOf('=');
        if (equals <= 0 || line.TrimStart().StartsWith('#'))
            return null;
        return new KeyValuePair<string, string>(line[..equals].Trim(), line[(equals + 1)..].Trim());
    }

    // ---------------------------------------------------------------- sizes

    /// <summary>
    /// A size as config.ini writes it, in megabytes: "2048" or "2048M" (megabytes are the default unit for RAM),
    /// "2G", "512 MB", "800K"; null if it isn't a size.
    /// </summary>
    public static double? Megabytes(string? value, bool bareNumberIsBytes = false)
    {
        if (value is null)
            return null;
        var text = value.Trim().ToUpperInvariant().Replace(" ", "");
        if (text.EndsWith('B') && text.Length > 1 && !char.IsDigit(text[^2]))
            text = text[..^1];   // "512MB" -> "512M"
        var unit = text.Length > 0 && char.IsLetter(text[^1]) ? text[^1] : ' ';
        var number = unit == ' ' ? text : text[..^1];
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount))
            return null;
        return unit switch
        {
            'K' => amount / 1024,
            'M' => amount,
            'G' => amount * 1024,
            'T' => amount * 1024 * 1024,
            ' ' => bareNumberIsBytes ? amount / (1024 * 1024) : amount,
            _ => null
        };
    }
}

/// <summary>How the emulator draws: on the graphics card, in software, or the emulator's choice.</summary>
public enum EmulatorGraphics { Automatic, Hardware, Software }

/// <summary>
/// The settings people change most, read from and written to an emulator's config.ini: the rest is in the full
/// property list.
/// </summary>
/// <param name="DisplayName">Its name in lists (avd.ini.displayname).</param>
/// <param name="RamMegabytes">Memory (hw.ramSize).</param>
/// <param name="StorageGigabytes">Internal storage for apps and data (disk.dataPartition.size).</param>
/// <param name="CpuCores">Processor cores (hw.cpu.ncore).</param>
/// <param name="Graphics">GPU (hw.gpu.enabled, hw.gpu.mode).</param>
/// <param name="HardwareKeyboard">Typing on the computer's keyboard goes to the emulator (hw.keyboard).</param>
/// <param name="DeviceFrame">Draw the phone's frame around the screen (showDeviceFrame).</param>
public sealed record AvdSettings(
    string DisplayName,
    int RamMegabytes,
    double StorageGigabytes,
    int CpuCores,
    EmulatorGraphics Graphics,
    bool HardwareKeyboard,
    bool DeviceFrame)
{
    /// <summary>The settings in a config.ini; what's missing gets the emulator's own default.</summary>
    public static AvdSettings Read(AvdConfigFile config, string fallbackName)
    {
        var gpuEnabled = config.Get("hw.gpu.enabled") is "yes" or "true";
        var graphics = config.Get("hw.gpu.mode") switch
        {
            "host" when gpuEnabled => EmulatorGraphics.Hardware,
            "swiftshader_indirect" or "swiftshader" or "guest" => EmulatorGraphics.Software,
            _ when !gpuEnabled && config.Get("hw.gpu.enabled") is not null => EmulatorGraphics.Software,
            _ => EmulatorGraphics.Automatic
        };
        return new AvdSettings(
            config.Get("avd.ini.displayname") is { Length: > 0 } name ? name : fallbackName,
            (int)Math.Round(AvdConfigFile.Megabytes(config.Get("hw.ramSize")) ?? 2048),
            Math.Round((AvdConfigFile.Megabytes(config.Get("disk.dataPartition.size"), bareNumberIsBytes: true) ?? 6144) / 1024, 1),
            int.TryParse(config.Get("hw.cpu.ncore"), out var cores) ? cores : 4,
            graphics,
            config.Get("hw.keyboard") is "yes" or "true",
            config.Get("showDeviceFrame") is not ("no" or "false"));
    }

    /// <summary>Write these settings into the config.ini (call <see cref="AvdConfigFile.Save"/> after).</summary>
    public void Apply(AvdConfigFile config)
    {
        config.Set("avd.ini.displayname", DisplayName);
        config.Set("hw.ramSize", $"{RamMegabytes}M");
        config.Set("disk.dataPartition.size", $"{StorageGigabytes.ToString("0.#", CultureInfo.InvariantCulture)}G");
        config.Set("hw.cpu.ncore", CpuCores.ToString(CultureInfo.InvariantCulture));
        config.Set("hw.gpu.enabled", Graphics == EmulatorGraphics.Software ? "no" : "yes");
        config.Set("hw.gpu.mode", Graphics switch
        {
            EmulatorGraphics.Hardware => "host",
            EmulatorGraphics.Software => "swiftshader_indirect",
            _ => "auto"
        });
        config.Set("hw.keyboard", HardwareKeyboard ? "yes" : "no");
        config.Set("showDeviceFrame", DeviceFrame ? "yes" : "no");
    }
}
