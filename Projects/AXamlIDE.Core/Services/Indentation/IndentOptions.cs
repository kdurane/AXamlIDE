using System.Collections.Generic;

namespace AXamlIDE.Services.Indentation;

/// <summary>Where a file's indentation came from, shown in the status bar's tooltip.</summary>
public enum IndentSource
{
    /// <summary>Settings > Text Editor's indent size and tabs-or-spaces.</summary>
    Settings,

    /// <summary>Looked at in the file when it opened (VS Code's "Detect Indentation").</summary>
    Detected,

    /// <summary>An .editorconfig's indent_style / indent_size.</summary>
    EditorConfig
}

/// <summary>
/// How a file is indented: tabs or <see cref="Size"/> spaces per level (with tabs, Size is how wide a tab shows,
/// and what's sent to the language server as tabSize).
/// </summary>
public sealed record IndentOptions(bool UseTabs, int Size, IndentSource Source)
{
    public static IndentOptions Default { get; } = new(false, 4, IndentSource.Settings);

    /// <summary>What one level of indentation is: a tab, or Size spaces.</summary>
    public string Unit => UseTabs ? "\t" : new string(' ', Size);

    /// <summary>The status bar's text: "4 spaces" or "Tabs".</summary>
    public string Text => UseTabs ? "Tabs" : $"{Size} spaces";

    /// <summary>The status bar's tooltip: where it came from (and with tabs, how wide they show).</summary>
    public string Tip => (UseTabs ? $"Tabs, {Size} wide. " : "") + Source switch
    {
        IndentSource.EditorConfig => "From .editorconfig",
        IndentSource.Detected => "Found in the file (Settings > Text Editor > Detect indentation from the file)",
        _ => "From Settings > Text Editor"
    };

    /// <summary>
    /// A file's indentation: what .editorconfig says wins, property by property; then, with <paramref name="detect"/>,
    /// what the file already uses; then the settings. Sizes outside 1-16 are ignored.
    /// </summary>
    public static IndentOptions Resolve(
        IReadOnlyDictionary<string, string> editorConfig, string text, bool detect, bool settingsUseTabs, int settingsSize)
    {
        bool? useTabs = editorConfig.GetValueOrDefault("indent_style") switch
        {
            "tab" => true,
            "space" => false,
            _ => null
        };
        var tabWidth = ParseSize(editorConfig.GetValueOrDefault("tab_width"));
        var indentSize = editorConfig.GetValueOrDefault("indent_size") == "tab" ? tabWidth : ParseSize(editorConfig.GetValueOrDefault("indent_size"));
        // With tabs, the width that matters is the tab's; tab_width falls back to indent_size (and back again).
        int? size = useTabs == true ? tabWidth ?? indentSize : indentSize ?? (useTabs == false ? null : tabWidth);
        var fromEditorConfig = useTabs is not null || size is not null;

        var detected = false;
        if (detect && (useTabs is null || size is null) && IndentDetection.Detect(text) is { } found)
        {
            useTabs ??= found.UsesTabs;
            if (!useTabs.Value && !found.UsesTabs)
                size ??= found.SpaceSize;   // a tab's width can't be seen in the file: that stays the setting's
            detected = true;
        }

        return new IndentOptions(
            useTabs ?? settingsUseTabs,
            size ?? settingsSize,
            fromEditorConfig ? IndentSource.EditorConfig : detected ? IndentSource.Detected : IndentSource.Settings);
    }

    private static int? ParseSize(string? value) => int.TryParse(value, out var size) && size is >= 1 and <= 16 ? size : null;
}
