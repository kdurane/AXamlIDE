using System;
using System.Collections.ObjectModel;
using System.Linq;
using AXamlIDE.Models;
using AXamlIDE.Services.Running;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AXamlIDE.ViewModels;

/// <summary>
/// An emulator's Edit Settings window: the common settings on top, and every property of its config.ini below (filtered
/// by typing), for the rest. Save writes the changed values; the emulator picks them up when it next starts.
/// </summary>
public sealed partial class EmulatorSettingsViewModel : ObservableObject
{
    private readonly AvdConfigFile _config;
    private readonly AvdSettings _loaded;

    public EmulatorSettingsViewModel(AndroidVirtualDevice device)
    {
        Device = device;
        _config = AvdConfigFile.Load(device.Folder);
        _loaded = AvdSettings.Read(_config, device.DisplayName);
        Settings = new AvdSettingsEditor(_loaded);
        AllProperties = _config.Entries.OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => new AvdPropertyRow(entry.Key, entry.Value)).ToList();
        FilterProperties();
    }

    public AndroidVirtualDevice Device { get; }

    public AvdSettingsEditor Settings { get; }

    private System.Collections.Generic.List<AvdPropertyRow> AllProperties { get; }

    /// <summary>The properties shown: those whose key, value or description has the filter text.</summary>
    public ObservableCollection<AvdPropertyRow> Properties { get; } = [];

    [ObservableProperty] public partial string PropertyFilter { get; set; } = "";

    [ObservableProperty] public partial string Status { get; set; } = "";

    /// <summary>Saved: the window closes.</summary>
    public event Action? Saved;

    partial void OnPropertyFilterChanged(string value) => FilterProperties();

    private void FilterProperties()
    {
        var filter = PropertyFilter.Trim();
        Properties.Clear();
        foreach (var row in AllProperties.Where(row => filter.Length == 0
                     || row.Key.Contains(filter, StringComparison.OrdinalIgnoreCase)
                     || row.Value.Contains(filter, StringComparison.OrdinalIgnoreCase)
                     || row.Description?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true))
            Properties.Add(row);
    }

    /// <summary>
    /// Write the changes: properties edited in the list first, then the common settings if they changed (so a change
    /// made above wins over the same key edited below).
    /// </summary>
    [RelayCommand]
    private void Save()
    {
        foreach (var row in AllProperties.Where(row => row.Value != row.OriginalValue))
            _config.Set(row.Key, row.Value.Trim());
        var settings = Settings.ToSettings();
        if (settings != _loaded)
            settings.Apply(_config);
        try
        {
            _config.Save();
            Saved?.Invoke();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Status = $"Couldn't save {Device.Folder}/config.ini: {ex.Message}";
        }
    }
}
