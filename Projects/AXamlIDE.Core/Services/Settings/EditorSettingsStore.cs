using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AXamlIDE.Models;
using AXamlIDE.Services.Keymaps;

namespace AXamlIDE.Services.Settings;

public sealed record EditorSettingsLoadResult(EditorSettings Settings, IReadOnlyList<string> Warnings);

public sealed class EditorSettingsStore(string? settingsPath = null)
{
    private const int CurrentSchemaVersion = 3;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string SettingsPath { get; } = settingsPath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "AXamlIDE",
        "settings.json");

    public EditorSettingsLoadResult Load()
    {
        string json;
        try
        {
            json = File.ReadAllText(SettingsPath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new EditorSettingsLoadResult(new EditorSettings(), []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new EditorSettingsLoadResult(new EditorSettings(),
                [$"Couldn't read editor settings at '{SettingsPath}': {ex.Message}"]);
        }

        PersistedEditorSettings? persisted;
        try
        {
            persisted = JsonSerializer.Deserialize<PersistedEditorSettings>(json);
        }
        catch (JsonException ex)
        {
            return new EditorSettingsLoadResult(new EditorSettings(),
                [$"Editor settings at '{SettingsPath}' contain invalid JSON: {ex.Message}"]);
        }

        if (persisted is null)
            return new EditorSettingsLoadResult(new EditorSettings(),
                [$"Editor settings at '{SettingsPath}' are empty or invalid; defaults are being used."]);

        if (persisted.SchemaVersion is < 1 or > CurrentSchemaVersion)
            return new EditorSettingsLoadResult(new EditorSettings(),
                [$"Editor settings version {persisted.SchemaVersion} is not supported; defaults are being used."]);

        var warnings = new List<string>();
        var defaults = new EditorSettings();
        var themeId = defaults.ThemeId;
        if (!string.IsNullOrWhiteSpace(persisted.Theme))
        {
            if (ThemeIds.Normalize(persisted.Theme) is { } known)
                themeId = known;
            else
                warnings.Add($"Unknown editor theme '{persisted.Theme}'; the default theme is being used.");
        }

        var fontFamily = defaults.FontFamily;
        if (persisted.FontFamily is not null)
        {
            if (persisted.FontFamily.Trim() == EditorSettings.LegacyDefaultFontFamily)
                fontFamily = EditorSettings.DefaultFontFamily;
            else if (IsValidFontFamily(persisted.FontFamily))
                fontFamily = persisted.FontFamily.Trim();
            else
                warnings.Add("The saved editor font family is invalid; the default is being used.");
        }

        var fontSize = defaults.FontSize;
        if (persisted.FontSize is { } savedFontSize)
        {
            if (double.IsFinite(savedFontSize) && savedFontSize is >= 6 and <= 72)
                fontSize = savedFontSize;
            else
                warnings.Add("The saved editor font size must be between 6 and 72; the default is being used.");
        }

        var keymapId = defaults.KeymapId;
        if (persisted.Keymap is not null)
        {
            if (KeymapLibrary.IsKnown(persisted.Keymap))
                keymapId = persisted.Keymap;
            else
                warnings.Add($"Unknown keymap '{persisted.Keymap}'; the Visual Studio keymap is being used.");
        }

        return new EditorSettingsLoadResult(new EditorSettings
        {
            ThemeId = themeId,
            FontFamily = fontFamily,
            FontSize = fontSize,
            UiFontSize = persisted.UiFontSize is { } ui && double.IsFinite(ui) && ui is >= EditorSettings.MinUiFontSize and <= EditorSettings.MaxUiFontSize
                ? ui
                : defaults.UiFontSize,
            ShowLineNumbers = persisted.ShowLineNumbers ?? defaults.ShowLineNumbers,
            HighlightCurrentLine = persisted.HighlightCurrentLine ?? defaults.HighlightCurrentLine,
            FontLigatures = persisted.FontLigatures ?? defaults.FontLigatures,
            WordWrap = persisted.WordWrap ?? defaults.WordWrap,
            ShowStandardToolbar = persisted.ShowStandardToolbar ?? defaults.ShowStandardToolbar,
            ShowTextEditorToolbar = persisted.ShowTextEditorToolbar ?? defaults.ShowTextEditorToolbar,
            ShowWhitespace = persisted.ShowWhitespace ?? defaults.ShowWhitespace,
            ScrollPastLastLine = persisted.ScrollPastLastLine is >= 0 and <= EditorSettings.MaxScrollPastLastLine
                ? persisted.ScrollPastLastLine.Value
                : defaults.ScrollPastLastLine,
            SolutionExplorerOnRight = persisted.SolutionExplorerOnRight ?? defaults.SolutionExplorerOnRight,
            FormatOnSave = persisted.FormatOnSave ?? defaults.FormatOnSave,
            Features = persisted.Features ?? defaults.Features,
            Panel = persisted.Panel is { } panel ? panel with { OpenTools = panel.OpenTools ?? [] } : defaults.Panel,
            Startup = Enum.TryParse<StartupAction>(persisted.Startup, out var startup) && Enum.IsDefined(startup) ? startup : defaults.Startup,
            KeymapId = keymapId,
            SkippedTemplateUpdates = persisted.SkippedTemplateUpdates ?? defaults.SkippedTemplateUpdates
        }, warnings);
    }

    public void Save(EditorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!IsValidFontFamily(settings.FontFamily))
            throw new ArgumentException("Editor font family must contain 1 to 256 non-control characters.", nameof(settings));
        if (!double.IsFinite(settings.FontSize) || settings.FontSize is < 6 or > 72)
            throw new ArgumentOutOfRangeException(nameof(settings), "Editor font size must be between 6 and 72.");
        if (!double.IsFinite(settings.UiFontSize) || settings.UiFontSize is < EditorSettings.MinUiFontSize or > EditorSettings.MaxUiFontSize)
            throw new ArgumentOutOfRangeException(nameof(settings), $"Interface text size must be between {EditorSettings.MinUiFontSize} and {EditorSettings.MaxUiFontSize}.");
        if (settings.ScrollPastLastLine is < 0 or > EditorSettings.MaxScrollPastLastLine)
            throw new ArgumentOutOfRangeException(nameof(settings), $"Lines past the last line must be between 0 and {EditorSettings.MaxScrollPastLastLine}.");
        if (!ThemeIds.IsKnown(settings.ThemeId!))
            throw new ArgumentOutOfRangeException(nameof(settings), "Editor theme is not supported.");

        var directory = Path.GetDirectoryName(SettingsPath)
            ?? throw new InvalidOperationException("The editor settings path must have a parent directory.");
        Directory.CreateDirectory(directory);

        var persisted = new PersistedEditorSettings
        {
            SchemaVersion = CurrentSchemaVersion,
            Theme = settings.ThemeId,
            FontFamily = settings.FontFamily,
            FontSize = settings.FontSize,
            UiFontSize = settings.UiFontSize,
            ShowLineNumbers = settings.ShowLineNumbers,
            HighlightCurrentLine = settings.HighlightCurrentLine,
            FontLigatures = settings.FontLigatures,
            WordWrap = settings.WordWrap,
            ShowStandardToolbar = settings.ShowStandardToolbar,
            ShowTextEditorToolbar = settings.ShowTextEditorToolbar,
            ShowWhitespace = settings.ShowWhitespace,
            ScrollPastLastLine = settings.ScrollPastLastLine,
            SolutionExplorerOnRight = settings.SolutionExplorerOnRight,
            FormatOnSave = settings.FormatOnSave,
            Features = settings.Features,
            Panel = settings.Panel,
            Startup = settings.Startup.ToString(),
            Keymap = settings.KeymapId,
            SkippedTemplateUpdates = settings.SkippedTemplateUpdates
        };
        var tempPath = SettingsPath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(persisted, JsonOptions));
        File.Move(tempPath, SettingsPath, overwrite: true);
    }

    private static bool IsValidFontFamily(string value)
        => !string.IsNullOrWhiteSpace(value)
           && value.Length <= 256
           && !value.Any(char.IsControl);

    private sealed class PersistedEditorSettings
    {
        public int SchemaVersion { get; init; }
        public string? Theme { get; init; }
        public string? FontFamily { get; init; }
        public double? FontSize { get; init; }
        public double? UiFontSize { get; init; }
        public bool? ShowLineNumbers { get; init; }
        public bool? HighlightCurrentLine { get; init; }
        public bool? FontLigatures { get; init; }
        public bool? WordWrap { get; init; }
        public bool? ShowStandardToolbar { get; init; }
        public bool? ShowTextEditorToolbar { get; init; }
        public bool? ShowWhitespace { get; init; }
        public int? ScrollPastLastLine { get; init; }
        public bool? SolutionExplorerOnRight { get; init; }
        public bool? FormatOnSave { get; init; }

        // Saved as the record itself: a feature missing from the file keeps the default its property starts with.
        public EditorFeatureSettings? Features { get; init; }
        public PanelSettings? Panel { get; init; }
        public string? Startup { get; init; }
        public string? Keymap { get; init; }
        public string? SkippedTemplateUpdates { get; init; }
    }
}
