using System;
using System.ComponentModel;
using System.Threading.Tasks;
using AXamlIDE.Commands;
using AXamlIDE.Models;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Documents;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Dock.Model.Mvvm.Controls;

namespace AXamlIDE.ViewModels;

/// <summary>What a document tab's right-click menu needs (shared by every tab; made by DockLayoutViewModel).</summary>
public sealed record TabActions(DocumentCommands Documents, IClipboardService Clipboard, IDialogService Dialogs, IMessenger Messenger,
    DocumentManager OpenDocuments);

/// <summary>
/// One document tab in the dock layout, for one <see cref="OpenDocument"/>. Its view (Views/DocumentView:
/// the editor, and the preview for AXAML) is made by Views/DockViewCache and moves with the tab between
/// tab strips and windows. Each AXAML tab has its own preview mode and split. The tab's right-click menu
/// (Styles/DockStyles.axaml) binds to the commands here.
/// </summary>
public sealed partial class DocumentDockable : Document
{
    private readonly TabActions _actions;

    public DocumentDockable(OpenDocument document, TabActions actions, PreviewMode mode, PreviewSplit split, bool previewFirst)
    {
        Document = document;
        _actions = actions;
        Id = document.Path;
        Title = document.DisplayTitle;
        CanPin = false;
        PreviewMode = mode;
        PreviewSplit = split;
        PreviewFirst = previewFirst;
        document.PropertyChanged += OnDocumentPropertyChanged;
        Status = new DocumentStatusViewModel(document, actions.Documents, actions.OpenDocuments, actions.Messenger);

        SetPreviewModeCommand = new RelayCommand<PreviewMode>(value => PreviewMode = value);
        TogglePreviewSplitCommand = new RelayCommand(() =>
            PreviewSplit = PreviewSplit == PreviewSplit.SideBySide ? PreviewSplit.Stacked : PreviewSplit.SideBySide);
        SwapPreviewSideCommand = new RelayCommand(() => PreviewFirst = !PreviewFirst);
        ReloadFromDiskCommand = new RelayCommand(() => Document.ReloadFromDisk());
        KeepMineCommand = new RelayCommand(Document.KeepOwnChanges);
    }

    public OpenDocument Document { get; }

    /// <summary>The bar along the bottom of the tab's editor: the file's problems, Ln/Col, line endings, encoding...</summary>
    public DocumentStatusViewModel Status { get; }

    /// <summary>For the tab menu's bindings: a file tab (a page tab, like NuGet or a diff, isn't one).</summary>
    public bool IsFileTab => true;

    /// <summary>AXAML files (the designer) and Markdown files have a preview, and the mode/split buttons.</summary>
    public bool IsPreviewable => IsXaml || IsMarkdown;

    /// <summary>An AXAML file: its preview is the designer (PreviewPaneView).</summary>
    public bool IsXaml => PreviewPaneViewModel.IsPreviewable(Document);

    /// <summary>A Markdown file: its preview is the rendered page (MarkdownPreviewView).</summary>
    public bool IsMarkdown => Document.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                              || Document.Path.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase);

    /// <summary>The preview-only button's name: the designer for AXAML, the rendered page for Markdown.</summary>
    public string PreviewOnlyLabel => IsMarkdown ? "Preview" : "Design";

    /// <summary>Code only, split, or design only. Ignored (always code) when the file isn't previewable.</summary>
    [ObservableProperty]
    public partial PreviewMode PreviewMode { get; set; }

    [ObservableProperty]
    public partial PreviewSplit PreviewSplit { get; set; }

    /// <summary>Preview before the code: on the left (side by side) or on top (stacked).</summary>
    [ObservableProperty]
    public partial bool PreviewFirst { get; set; }

    public RelayCommand<PreviewMode> SetPreviewModeCommand { get; }
    public RelayCommand SwapPreviewSideCommand { get; }
    public RelayCommand TogglePreviewSplitCommand { get; }

    /// <summary>The "changed on disk" bar: take the disk's text (Ctrl+Z gets the edits back), or keep the edits.</summary>
    public RelayCommand ReloadFromDiskCommand { get; }
    public RelayCommand KeepMineCommand { get; }

    // ---------------------------------------------------------------- the tab's menu

    [RelayCommand] private Task CloseTab() => _actions.Documents.CloseDocumentCommand.ExecuteAsync(Document);
    [RelayCommand] private Task CloseOtherTabs() => _actions.Documents.CloseOthersCommand.ExecuteAsync(Document);
    [RelayCommand] private Task CloseAllTabs() => _actions.Documents.CloseAllCommand.ExecuteAsync(null);
    [RelayCommand] private Task CloseAllButPinnedTabs() => _actions.Documents.CloseAllButPinnedCommand.ExecuteAsync(null);
    [RelayCommand] private void TogglePinTab() => _actions.Documents.TogglePinCommand.Execute(Document);

    /// <summary>The tab is pinned: its pin button shows, and its menu says Unpin Tab.</summary>
    public bool IsPinned => Document.IsPinned;

    /// <summary>
    /// The editor is split: the file shown twice in this tab (Views/DocumentView makes the second view, below the
    /// first or, with <see cref="IsEditorSplitRight"/>, to its right).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSplitDown), nameof(CanSplitRight))]
    public partial bool IsEditorSplit { get; set; }

    /// <summary>The split's second view is to the right of the first (side by side), not below it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSplitDown), nameof(CanSplitRight))]
    public partial bool IsEditorSplitRight { get; set; }

    /// <summary>The menus offer Split Down unless it's split that way already (from Right it turns the split).</summary>
    public bool CanSplitDown => !IsEditorSplit || IsEditorSplitRight;

    public bool CanSplitRight => !IsEditorSplit || !IsEditorSplitRight;

    [RelayCommand]
    private void SplitDown()
    {
        IsEditorSplitRight = false;
        IsEditorSplit = true;
    }

    [RelayCommand]
    private void SplitRight()
    {
        IsEditorSplitRight = true;
        IsEditorSplit = true;
    }

    [RelayCommand] private void RemoveSplit() => IsEditorSplit = false;

    public string PinHeader => Document.IsPinned ? "Unpi_n Tab" : "Pi_n Tab";

    /// <summary>The tab's pin button's tooltip.</summary>
    public string PinTip => Document.IsPinned ? "Unpin Tab" : "Pin Tab";
    [RelayCommand] private Task SaveTab() => _actions.Documents.SaveDocumentCommand.ExecuteAsync(Document);
    [RelayCommand] private Task CopyFullPath() => _actions.Clipboard.SetTextAsync(Document.Path);
    [RelayCommand] private Task OpenContainingFolder() => _actions.Dialogs.OpenContainingFolderAsync(Document.Path);

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OpenDocument.DisplayTitle))
            Title = Document.DisplayTitle;
        else if (e.PropertyName == nameof(OpenDocument.IsPinned))
        {
            OnPropertyChanged(nameof(IsPinned));
            OnPropertyChanged(nameof(PinHeader));
            OnPropertyChanged(nameof(PinTip));
        }
    }
}
