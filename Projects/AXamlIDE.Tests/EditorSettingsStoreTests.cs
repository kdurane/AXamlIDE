using System;
using System.IO;
using AXamlIDE.Models;
using AXamlIDE.Services.Settings;

namespace AXamlIDE.Tests;

public sealed class EditorSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "axamlide-tests-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_directory, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Missing_file_gives_defaults_without_warnings()
    {
        var result = new EditorSettingsStore(SettingsPath).Load();

        Assert.Equal(new EditorSettings(), result.Settings);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Saved_settings_load_back()
    {
        var store = new EditorSettingsStore(SettingsPath);
        var settings = new EditorSettings { FontSize = 17, ShowLineNumbers = false, SolutionExplorerOnRight = true, FormatOnSave = true };

        store.Save(settings);

        Assert.Equal(settings, new EditorSettingsStore(SettingsPath).Load().Settings);
    }

    [Fact]
    public void Scroll_past_last_line_loads_back_and_bad_values_fall_back()
    {
        var store = new EditorSettingsStore(SettingsPath);
        store.Save(new EditorSettings { ScrollPastLastLine = 0 });
        Assert.Equal(0, new EditorSettingsStore(SettingsPath).Load().Settings.ScrollPastLastLine);

        Assert.Throws<ArgumentOutOfRangeException>(() => store.Save(new EditorSettings { ScrollPastLastLine = -1 }));

        File.WriteAllText(SettingsPath, """{ "ScrollPastLastLine": 5000 }""");
        Assert.Equal(new EditorSettings().ScrollPastLastLine, new EditorSettingsStore(SettingsPath).Load().Settings.ScrollPastLastLine);
    }

    [Fact]
    public void Switched_off_features_load_back()
    {
        var store = new EditorSettingsStore(SettingsPath);
        var settings = new EditorSettings { Features = new EditorFeatureSettings { InlayTypeHints = false, CodeLens = false } };

        store.Save(settings);

        Assert.Equal(settings, new EditorSettingsStore(SettingsPath).Load().Settings);
    }

    [Fact]
    public void The_bottom_panel_loads_back_as_it_was_left()
    {
        var store = new EditorSettingsStore(SettingsPath);
        var settings = new EditorSettings { Panel = new PanelSettings { Visible = false, OpenTools = ["terminal"] } };

        store.Save(settings);

        Assert.Equal(settings, new EditorSettingsStore(SettingsPath).Load().Settings);
    }

    [Fact]
    public void A_file_without_the_panel_shows_it_with_no_optional_tabs()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(SettingsPath, """{ "SchemaVersion": 3, "Panel": { "OpenTools": null } }""");

        Assert.Equal(new PanelSettings(), new EditorSettingsStore(SettingsPath).Load().Settings.Panel);
    }

    [Fact]
    public void Features_missing_from_the_file_keep_their_defaults()
    {
        Directory.CreateDirectory(_directory);
        // Written before a feature existed: only one of them is in the file.
        File.WriteAllText(SettingsPath, """{ "SchemaVersion": 3, "Features": { "CodeLens": false } }""");

        var features = new EditorSettingsStore(SettingsPath).Load().Settings.Features;

        Assert.Equal(new EditorFeatureSettings { CodeLens = false }, features);
    }

    [Fact]
    public void Invalid_json_gives_defaults_and_a_warning()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(SettingsPath, "{ not json");

        var result = new EditorSettingsStore(SettingsPath).Load();

        Assert.Equal(new EditorSettings(), result.Settings);
        Assert.Contains("invalid JSON", Assert.Single(result.Warnings));
    }
}
