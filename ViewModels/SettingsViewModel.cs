using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Keymaps;
using AXamlIDE.Services.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using TextMateSharp.Grammars;

namespace AXamlIDE.ViewModels;

/// <summary>
/// The live editor settings (the Settings window binds to it, the editor reads it through
/// <see cref="IEditorSettings"/>). Every change is saved immediately and raises PropertyChanged
/// for exactly the properties that changed.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IEditorSettings
{
    private readonly EditorSettingsStore _settingsStore;
    private readonly IMessenger _messenger;
    private EditorSettings _editorSettings;
    private EditorTheme _selectedTheme;

    public SettingsViewModel(EditorSettingsLoadResult loaded, EditorSettingsStore settingsStore, IMessenger messenger)
    {
        var settings = loaded.Settings;
        _editorSettings = settings;
        _settingsStore = settingsStore;
        _messenger = messenger;

        if (!AvailableEditorFontSizes.Contains(settings.FontSize))
            AvailableEditorFontSizes.Add(settings.FontSize);
        AvailableEditorFontFamilies =
        [
            .. new[]
                  {
                      settings.FontFamily,
                      EditorSettings.DefaultFontFamily,
                      "Consolas,Menlo,Monospace",
                      "Menlo,Monospace",
                      "Monospace"
                  }.Distinct(StringComparer.Ordinal)
        ];
        _selectedTheme = AvailableThemes.FirstOrDefault(t => t.Id == settings.ThemeId)
                         ?? AvailableThemes.First(t => t.Id == nameof(ThemeName.DarkPlus));
        _selectedKeymap = KeymapLibrary.Get(settings.KeymapId);
        ShortcutRows = BuildShortcutRows();
    }

    public ObservableCollection<EditorTheme> AvailableThemes { get; } =
    [
        .. Enum.GetValues<ThemeName>().Select(EditorTheme.BuiltIn),
              EditorTheme.Custom(ThemeIds.AxamlDark, "AXAML Dark", "avares://AXamlIDE/Assets/axaml-dark.json"),
          ];

    public ObservableCollection<string> AvailableEditorFontFamilies { get; }

    /// <summary>Settings > Appearance > Interface text size: 10 to 20 in half sizes (12 as designed).</summary>
    public IReadOnlyList<double> AvailableUiFontSizes { get; } =
        [.. Enumerable.Range(0, 21).Select(step => EditorSettings.MinUiFontSize + step * 0.5)];

    public double UiFontSize
    {
        get => _editorSettings.UiFontSize;
        set
        {
            value = Math.Clamp(value, EditorSettings.MinUiFontSize, EditorSettings.MaxUiFontSize);
            if (_editorSettings.UiFontSize == value)
                return;
            UpdateEditorSettings(_editorSettings with { UiFontSize = value });
        }
    }

    public ObservableCollection<double> AvailableEditorFontSizes { get; } =
        [.. Enumerable.Range(6, 67).Select(size => (double)size)];

    public bool FormatOnSave
    {
        get => _editorSettings.FormatOnSave;
        set
        {
            if (_editorSettings.FormatOnSave == value)
                return;
            UpdateEditorSettings(_editorSettings with { FormatOnSave = value });
        }
    }

    public EditorTheme SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            if (!SetProperty(ref _selectedTheme, value)) return;
            UpdateEditorSettings(_editorSettings with { ThemeId = value.Id });
        }
    }

    public string EditorFontFamily
    {
        get => _editorSettings.FontFamily;
        set
        {
            if (string.Equals(_editorSettings.FontFamily, value, StringComparison.Ordinal))
                return;
            UpdateEditorSettings(_editorSettings with { FontFamily = value });
        }
    }

    public double EditorFontSize
    {
        get => _editorSettings.FontSize;
        set
        {
            if (Math.Abs(_editorSettings.FontSize - value) < 0.01)
                return;
            UpdateEditorSettings(_editorSettings with { FontSize = value });
        }
    }

    /// <summary>Lines the editor scrolls past the last line; 0 stops there.</summary>
    public int ScrollPastLastLine
    {
        get => _editorSettings.ScrollPastLastLine;
        set
        {
            value = Math.Clamp(value, 0, EditorSettings.MaxScrollPastLastLine);
            if (_editorSettings.ScrollPastLastLine == value)
                return;
            UpdateEditorSettings(_editorSettings with { ScrollPastLastLine = value });
        }
    }

    public bool ShowLineNumbers
    {
        get => _editorSettings.ShowLineNumbers;
        set
        {
            if (_editorSettings.ShowLineNumbers == value)
                return;
            UpdateEditorSettings(_editorSettings with { ShowLineNumbers = value });
        }
    }

    public bool WordWrap
    {
        get => _editorSettings.WordWrap;
        set
        {
            if (_editorSettings.WordWrap == value)
                return;
            UpdateEditorSettings(_editorSettings with { WordWrap = value });
        }
    }

    public bool ShowWhitespace
    {
        get => _editorSettings.ShowWhitespace;
        set
        {
            if (_editorSettings.ShowWhitespace == value)
                return;
            UpdateEditorSettings(_editorSettings with { ShowWhitespace = value });
        }
    }

    public bool ShowStandardToolbar
    {
        get => _editorSettings.ShowStandardToolbar;
        set
        {
            if (_editorSettings.ShowStandardToolbar == value)
                return;
            UpdateEditorSettings(_editorSettings with { ShowStandardToolbar = value });
        }
    }

    public bool ShowTextEditorToolbar
    {
        get => _editorSettings.ShowTextEditorToolbar;
        set
        {
            if (_editorSettings.ShowTextEditorToolbar == value)
                return;
            UpdateEditorSettings(_editorSettings with { ShowTextEditorToolbar = value });
        }
    }

    /// <summary>View > Toolbars: show or hide one.</summary>
    [RelayCommand]
    private void ToggleStandardToolbar() => ShowStandardToolbar = !ShowStandardToolbar;

    [RelayCommand]
    private void ToggleTextEditorToolbar() => ShowTextEditorToolbar = !ShowTextEditorToolbar;

    /// <summary>View > Word Wrap and Show Whitespace (and their keys): flip the setting.</summary>
    [RelayCommand]
    private void ToggleWordWrap() => WordWrap = !WordWrap;

    [RelayCommand]
    private void ToggleShowWhitespace() => ShowWhitespace = !ShowWhitespace;

    public bool HighlightCurrentLine
    {
        get => _editorSettings.HighlightCurrentLine;
        set
        {
            if (_editorSettings.HighlightCurrentLine == value)
                return;
            UpdateEditorSettings(_editorSettings with { HighlightCurrentLine = value });
        }
    }

    public bool FontLigatures
    {
        get => _editorSettings.FontLigatures;
        set
        {
            if (_editorSettings.FontLigatures == value)
                return;
            UpdateEditorSettings(_editorSettings with { FontLigatures = value });
        }
    }

    public bool SolutionExplorerOnRight
    {
        get => _editorSettings.SolutionExplorerOnRight;
        set
        {
            if (_editorSettings.SolutionExplorerOnRight == value)
                return;
            UpdateEditorSettings(_editorSettings with { SolutionExplorerOnRight = value });
        }
    }

    public bool TrackActiveItem
    {
        get => Features.TrackActiveItem;
        set => SetFeatures(Features with { TrackActiveItem = value });
    }

    public bool CheckTemplateUpdates
    {
        get => Features.CheckTemplateUpdates;
        set => SetFeatures(Features with { CheckTemplateUpdates = value });
    }

    /// <summary>Don't offer these template package versions again ("Avalonia.Templates@12.2.1").</summary>
    public IReadOnlyList<string> SkippedTemplateUpdates
    {
        get => _editorSettings.SkippedTemplateUpdates.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        set => UpdateEditorSettings(_editorSettings with { SkippedTemplateUpdates = string.Join(' ', value) });
    }

    public bool ClaudeIdeTools
    {
        get => Features.ClaudeIdeTools;
        set => SetFeatures(Features with { ClaudeIdeTools = value });
    }

    /// <summary>The bottom panel as it was left (DockLayoutViewModel keeps it up to date and restores it at startup).</summary>
    public PanelSettings Panel
    {
        get => _editorSettings.Panel;
        set
        {
            if (_editorSettings.Panel == value)
                return;
            UpdateEditorSettings(_editorSettings with { Panel = value });
        }
    }

    /// <summary>The choices for <see cref="Startup"/>.</summary>
    public IReadOnlyList<StartupChoice> StartupChoices { get; } =
    [
        new(StartupAction.StartWindow, "Show start window"),
        new(StartupAction.LastWorkspace, "Most recent solution"),
        new(StartupAction.Empty, "Empty environment")
    ];

    public StartupAction Startup
    {
        get => _editorSettings.Startup;
        set
        {
            if (_editorSettings.Startup == value)
                return;
            UpdateEditorSettings(_editorSettings with { Startup = value });
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedStartup));
        }
    }

    public StartupChoice SelectedStartup
    {
        get => StartupChoices.First(choice => choice.Value == Startup);
        set => Startup = value.Value;
    }

    // ---------------------------------------------------------------- the helpers that can be switched off

    public EditorFeatureSettings Features => _editorSettings.Features;

    public bool AutoCloseBraces
    {
        get => Features.AutoCloseBraces;
        set => SetFeatures(Features with { AutoCloseBraces = value });
    }

    public bool SplitStringsOnEnter
    {
        get => Features.SplitStringsOnEnter;
        set => SetFeatures(Features with { SplitStringsOnEnter = value });
    }

    public bool SurroundSelection
    {
        get => Features.SurroundSelection;
        set => SetFeatures(Features with { SurroundSelection = value });
    }

    public bool AutoCloseXamlTags
    {
        get => Features.AutoCloseXamlTags;
        set => SetFeatures(Features with { AutoCloseXamlTags = value });
    }

    public bool LinkedXamlTagEditing
    {
        get => Features.LinkedXamlTagEditing;
        set => SetFeatures(Features with { LinkedXamlTagEditing = value });
    }

    public bool FormatXamlOnSave
    {
        get => Features.FormatXamlOnSave;
        set => SetFeatures(Features with { FormatXamlOnSave = value });
    }

    /// <summary>The choices for <see cref="XamlIndentSize"/> (1 and up; nobody indents XAML by more than 8).</summary>
    public IReadOnlyList<int> AvailableIndentSizes { get; } = [.. Enumerable.Range(1, 8)];

    public int IndentSize
    {
        get => Features.IndentSize;
        set => SetFeatures(Features with { IndentSize = value });
    }

    public bool IndentWithTabs
    {
        get => Features.IndentWithTabs;
        set => SetFeatures(Features with { IndentWithTabs = value });
    }

    public bool NavigateToGeneratedCode
    {
        get => Features.NavigateToGeneratedCode;
        set => SetFeatures(Features with { NavigateToGeneratedCode = value });
    }

    public bool DetectIndentation
    {
        get => Features.DetectIndentation;
        set => SetFeatures(Features with { DetectIndentation = value });
    }

    public int XamlIndentSize
    {
        get => Features.XamlIndentSize;
        set => SetFeatures(Features with { XamlIndentSize = value });
    }

    public bool SuggestPropertyAccessors
    {
        get => Features.SuggestPropertyAccessors;
        set => SetFeatures(Features with { SuggestPropertyAccessors = value });
    }

    public bool FileScopedNamespaceOnSemicolon
    {
        get => Features.FileScopedNamespaceOnSemicolon;
        set => SetFeatures(Features with { FileScopedNamespaceOnSemicolon = value });
    }

    public bool FormatBlockOnBrace
    {
        get => Features.FormatBlockOnBrace;
        set => SetFeatures(Features with { FormatBlockOnBrace = value });
    }

    public bool FormatStatementOnSemicolon
    {
        get => Features.FormatStatementOnSemicolon;
        set => SetFeatures(Features with { FormatStatementOnSemicolon = value });
    }

    public bool CompletionWhileTyping
    {
        get => Features.CompletionWhileTyping;
        set => SetFeatures(Features with { CompletionWhileTyping = value });
    }

    public bool CompletionFromUnimportedNamespaces
    {
        get => Features.CompletionFromUnimportedNamespaces;
        set => SetFeatures(Features with { CompletionFromUnimportedNamespaces = value });
    }

    public bool AddMissingUsings
    {
        get => Features.AddMissingUsings;
        set => SetFeatures(Features with { AddMissingUsings = value });
    }

    public bool ParameterInfoWhileTyping
    {
        get => Features.ParameterInfoWhileTyping;
        set => SetFeatures(Features with { ParameterInfoWhileTyping = value });
    }

    public bool SnippetsInCompletion
    {
        get => Features.SnippetsInCompletion;
        set => SetFeatures(Features with { SnippetsInCompletion = value });
    }

    public bool TabExpandsSnippets
    {
        get => Features.TabExpandsSnippets;
        set => SetFeatures(Features with { TabExpandsSnippets = value });
    }

    public bool QuickInfoOnHover
    {
        get => Features.QuickInfoOnHover;
        set => SetFeatures(Features with { QuickInfoOnHover = value });
    }

    public bool SemanticHighlighting
    {
        get => Features.SemanticHighlighting;
        set => SetFeatures(Features with { SemanticHighlighting = value });
    }

    public bool CodeLensAuthor
    {
        get => Features.CodeLensAuthor;
        set => SetFeatures(Features with { CodeLensAuthor = value });
    }

    /// <summary>Settings > Navigation > Navigation bar: drop-downs, breadcrumbs, or none.</summary>
    public IReadOnlyList<NavigationBarOption> AvailableNavigationBars { get; } =
    [
        new(NavigationBarStyle.DropDowns, "Drop-downs: Project | Type | Member"),
        new(NavigationBarStyle.Breadcrumbs, "Breadcrumbs: Namespace › Type › Member"),
        new(NavigationBarStyle.Off, "None")
    ];

    public NavigationBarOption SelectedNavigationBar
    {
        get => AvailableNavigationBars.First(option => option.Style == Features.NavigationBar);
        set
        {
            if (value is null || value.Style == Features.NavigationBar)
                return;
            SetFeatures(Features with { NavigationBar = value.Style });
        }
    }

    public bool SortNavigationBarByName
    {
        get => Features.SortNavigationBarByName;
        set => SetFeatures(Features with { SortNavigationBarByName = value });
    }

    /// <summary>The A–Z button in the navigation bar's lists (and its command): A–Z or file order.</summary>
    [RelayCommand]
    private void ToggleNavigationBarSort() => SortNavigationBarByName = !SortNavigationBarByName;

    public bool StickyScroll
    {
        get => Features.StickyScroll;
        set => SetFeatures(Features with { StickyScroll = value });
    }

    public int StickyScrollMaxLines
    {
        get => Features.StickyScrollMaxLines;
        set => SetFeatures(Features with { StickyScrollMaxLines = Math.Clamp(value, 1, 10) });
    }

    public bool WrapDocumentTabs
    {
        get => Features.WrapDocumentTabs;
        set => SetFeatures(Features with { WrapDocumentTabs = value });
    }

    public bool CodeLens
    {
        get => Features.CodeLens;
        set => SetFeatures(Features with { CodeLens = value });
    }

    public bool InlayParameterHints
    {
        get => Features.InlayParameterHints;
        set => SetFeatures(Features with { InlayParameterHints = value });
    }

    public bool InlayTypeHints
    {
        get => Features.InlayTypeHints;
        set => SetFeatures(Features with { InlayTypeHints = value });
    }

    public bool HighlightSelectionOccurrences
    {
        get => Features.HighlightSelectionOccurrences;
        set => SetFeatures(Features with { HighlightSelectionOccurrences = value });
    }

    public bool HighlightSymbolUses
    {
        get => Features.HighlightSymbolUses;
        set => SetFeatures(Features with { HighlightSymbolUses = value });
    }

    public bool ColorSwatches
    {
        get => Features.ColorSwatches;
        set => SetFeatures(Features with { ColorSwatches = value });
    }

    public bool FindUnusedCode
    {
        get => Features.FindUnusedCode;
        set => SetFeatures(Features with { FindUnusedCode = value });
    }

    public bool XamlCheckMissingDataType
    {
        get => Features.XamlCheckMissingDataType;
        set => SetFeatures(Features with { XamlCheckMissingDataType = value });
    }

    public bool XamlCheckHardcodedColors
    {
        get => Features.XamlCheckHardcodedColors;
        set => SetFeatures(Features with { XamlCheckHardcodedColors = value });
    }

    public bool XamlCheckIconButtonNames
    {
        get => Features.XamlCheckIconButtonNames;
        set => SetFeatures(Features with { XamlCheckIconButtonNames = value });
    }

    public bool ResourceBrowser
    {
        get => Features.ResourceBrowser;
        set => SetFeatures(Features with { ResourceBrowser = value });
    }

    public bool LiveVisualTree
    {
        get => Features.LiveVisualTree;
        set => SetFeatures(Features with { LiveVisualTree = value });
    }

    public bool XamlHotReload
    {
        get => Features.XamlHotReload;
        set => SetFeatures(Features with { XamlHotReload = value });
    }

    public bool CSharpHotReload
    {
        get => Features.CSharpHotReload;
        set => SetFeatures(Features with { CSharpHotReload = value });
    }

    public bool MultipleCarets
    {
        get => Features.MultipleCarets;
        set => SetFeatures(Features with { MultipleCarets = value });
    }

    public bool SolutionWideAnalysis
    {
        get => Features.SolutionWideAnalysis;
        set => SetFeatures(Features with { SolutionWideAnalysis = value });
    }

    public bool InlineDebugValues
    {
        get => Features.InlineDebugValues;
        set => SetFeatures(Features with { InlineDebugValues = value });
    }

    public bool BreakOnAllExceptions
    {
        get => Features.BreakOnAllExceptions;
        set => SetFeatures(Features with { BreakOnAllExceptions = value });
    }

    /// <summary>The debugger choices, as Settings > Debugging lists them.</summary>
    public IReadOnlyList<DebuggerOption> AvailableDebuggers { get; } =
    [
        new(Services.Debugging.DebuggerChoice.Automatic, "Automatic (SharpDbg with .NET 11)"),
        new(Services.Debugging.DebuggerChoice.SharpDbg, "SharpDbg"),
        new(Services.Debugging.DebuggerChoice.NetCoreDbg, "netcoredbg")
    ];

    public DebuggerOption SelectedDebugger
    {
        get => AvailableDebuggers.First(option => option.Choice == Features.Debugger);
        set
        {
            if (value is null || value.Choice == Features.Debugger)
                return;
            SetFeatures(Features with { Debugger = value.Choice });
            OnPropertyChanged(nameof(DebuggerDescription));
        }
    }

    /// <summary>Which debugger the choice means on this machine (SharpDbg needs .NET 11).</summary>
    public string DebuggerDescription => Services.Debugging.DebugAdapters.Describe(Features.Debugger);

    public bool JustMyCode
    {
        get => Features.JustMyCode;
        set => SetFeatures(Features with { JustMyCode = value });
    }

    public bool RememberBreakpoints
    {
        get => Features.RememberBreakpoints;
        set => SetFeatures(Features with { RememberBreakpoints = value });
    }

    /// <summary>Change the features; PropertyChanged names the property set (for its checkbox) and <c>Features</c> (for the editor).</summary>
    private void SetFeatures(EditorFeatureSettings features, [CallerMemberName] string? propertyName = null)
    {
        if (features == _editorSettings.Features)
            return;
        UpdateEditorSettings(_editorSettings with { Features = features });
        OnPropertyChanged(propertyName);
        OnPropertyChanged(nameof(FontLigatures));
    }

    private void UpdateEditorSettings(EditorSettings settings)
    {
        var old = _editorSettings;
        _editorSettings = settings;
        if (old.FontFamily != settings.FontFamily) OnPropertyChanged(nameof(EditorFontFamily));
        if (old.FontSize != settings.FontSize) OnPropertyChanged(nameof(EditorFontSize));
        if (old.UiFontSize != settings.UiFontSize) OnPropertyChanged(nameof(UiFontSize));
        if (old.ShowLineNumbers != settings.ShowLineNumbers) OnPropertyChanged(nameof(ShowLineNumbers));
        if (old.HighlightCurrentLine != settings.HighlightCurrentLine) OnPropertyChanged(nameof(HighlightCurrentLine));
        if (old.WordWrap != settings.WordWrap) OnPropertyChanged(nameof(WordWrap));
        if (old.ShowStandardToolbar != settings.ShowStandardToolbar) OnPropertyChanged(nameof(ShowStandardToolbar));
        if (old.ShowTextEditorToolbar != settings.ShowTextEditorToolbar) OnPropertyChanged(nameof(ShowTextEditorToolbar));
        if (old.ShowWhitespace != settings.ShowWhitespace) OnPropertyChanged(nameof(ShowWhitespace));
        if (old.ScrollPastLastLine != settings.ScrollPastLastLine) OnPropertyChanged(nameof(ScrollPastLastLine));
        if (old.SolutionExplorerOnRight != settings.SolutionExplorerOnRight) OnPropertyChanged(nameof(SolutionExplorerOnRight));
        if (old.FormatOnSave != settings.FormatOnSave) OnPropertyChanged(nameof(FormatOnSave));
        if (old.Features != settings.Features) OnPropertyChanged(nameof(Features));

        try
        {
            _settingsStore.Save(_editorSettings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _messenger.Send(new StatusMessage($"Couldn't save editor settings: {ex.Message}"));
        }
    }
}

/// <summary>One "On startup, open" choice in Settings > Environment.</summary>
public sealed record StartupChoice(StartupAction Value, string Text);

/// <summary>One choice in Settings > Debugging > Debugger.</summary>
public sealed record DebuggerOption(AXamlIDE.Services.Debugging.DebuggerChoice Choice, string Label);

public sealed record NavigationBarOption(NavigationBarStyle Style, string Label);
