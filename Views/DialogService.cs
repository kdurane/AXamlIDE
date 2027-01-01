using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using AXamlIDE.Models;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Publishing;
using AXamlIDE.Services.Workspace;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>
/// The "build a Window, ShowDialog(Owner)" helpers. Implements <see cref="IDialogService"/> so view
/// models and editor controllers depend on the interface, not on the Window.
/// Dialogs are owned by the app's main window, looked up when each dialog opens.
/// </summary>
/// <param name="settings">The live settings the Settings window edits.</param>
public sealed class DialogService(SettingsViewModel settings) : IDialogService
{
    private static Window Owner =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
        ?? throw new InvalidOperationException("Dialogs need the main window, which isn't open yet.");

    /// <summary>
    /// Shows a dialog built here with the app's own title bar (Views/WindowTitleBar.axaml), as the XAML windows have.
    /// Message boxes have no caption buttons (their own buttons close them); pickers keep a close button.
    /// </summary>
    private static Task ShowWithTitleBar(Window dialog, bool closeButton = false)
    {
        WindowTitleBar.Apply(dialog, closeButton);
        return dialog.ShowDialog(Owner);
    }

    // ------------------------------------------------------------ save prompt

    public Task<SaveChoice> AskSaveAsync(OpenDocument doc) => AskSaveAsync([doc]);

    public async Task<SaveChoice> AskSaveAsync(IReadOnlyList<OpenDocument> documents)
    {
        var window = new SaveChangesWindow { DataContext = new SaveChangesViewModel([.. documents.Select(d => d.Path)]) };
        // Closed any other way (Alt+F4) = Cancel.
        return await window.ShowDialog<SaveChoice?>(Owner) ?? SaveChoice.Cancel;
    }

    // ------------------------------------------------------------- quick open

    public async Task<string?> ShowQuickOpenDialogAsync(IReadOnlyList<string> files)
    {
        string? selectedPath = null;
        var results = new ListBox { MaxHeight = 420, MinWidth = 560 };
        var query = new TextBox { PlaceholderText = "Type a file name..." };
        var window = new Window
        {
            Title = "Quick Open",
            Width = 620,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        query.TextChanged += (_, _) => UpdateResults();
        query.KeyDown += (_, args) =>
        {
            switch (args.Key)
            {
                case Key.Enter:
                    args.Handled = true;
                    AcceptSelection();
                    break;
                case Key.Down when results.ItemCount > 0:
                    results.Focus();
                    results.SelectedIndex = Math.Min(results.SelectedIndex + 1, results.ItemCount - 1);
                    args.Handled = true;
                    break;
            }
        };
        results.DoubleTapped += (_, _) => AcceptSelection();
        results.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            AcceptSelection();
        };

        UpdateResults();
        window.Content = new StackPanel
        {
            Margin = new Thickness(12),
            Spacing = 8,
            Children = { query, results }
        };
        window.Opened += (_, _) => query.Focus();
        await ShowWithTitleBar(window, closeButton: true);
        return selectedPath;

        void UpdateResults()
        {
            var text = query.Text?.Trim() ?? "";
            var filtered = files
                .Where(path => text.Length == 0
                               || Path.GetFileName(path).Contains(text, StringComparison.OrdinalIgnoreCase)
                               || path.Contains(text, StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => Path.GetFileName(path).Equals(text, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Take(100)
                .ToArray();
            results.ItemsSource = filtered;
            results.SelectedIndex = filtered.Length > 0 ? 0 : -1;
        }

        void AcceptSelection()
        {
            if (results.SelectedItem is not string path) return;
            selectedPath = path;
            window.Close();
        }
    }

    // ---------------------------------------------------------- location list

    public async Task<LspLocation?> PickLocationAsync(
        string title,
        IReadOnlyList<LspLocation> locations,
        Func<LspLocation, string> display)
    {
        var index = await PickIndexAsync(title, "Select a result to navigate.", [.. locations.Select(display)]);
        return index is { } i ? locations[i] : null;
    }

    public async Task<string?> PickAsync(string title, string prompt, IReadOnlyList<string> items)
    {
        var index = await PickIndexAsync(title, prompt, items);
        return index is { } i ? items[i] : null;
    }

    /// <summary>A list to pick from (double-click or Enter); the chosen index, or null if closed.</summary>
    private static async Task<int?> PickIndexAsync(string title, string prompt, IReadOnlyList<string> items)
    {
        int? selected = null;
        // A line too long for the window ends in "..." and shows whole in its tooltip; the window can be widened.
        var list = new ListBox
        {
            MaxHeight = 420,
            ItemsSource = items,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((item, _) =>
            {
                var line = new TextBlock { Text = item, TextTrimming = TextTrimming.CharacterEllipsis };
                ToolTip.SetTip(line, item);
                return line;
            })
        };
        var window = new Window
        {
            Title = title,
            Width = 820,
            MinWidth = 400,
            SizeToContent = SizeToContent.Height,
            CanResize = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(12),
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = prompt },
                    list
                }
            }
        };

        list.SelectedIndex = 0;
        list.DoubleTapped += (_, _) => Accept();
        list.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            Accept();
        };
        await ShowWithTitleBar(window, closeButton: true);
        return selected;

        void Accept()
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= items.Count)
                return;
            selected = list.SelectedIndex;
            window.Close();
        }
    }

    // ---------------------------------------------------------------- rename

    public async Task<RenameChoice> ConfirmRenameAsync(
        IReadOnlyDictionary<string, List<(LspRange Range, string NewText)>> changes, string? fileRename = null)
    {
        var choice = RenameChoice.Cancel;
        var renameFile = new CheckBox { Content = $"Rename the file too: {fileRename}", IsChecked = true, IsVisible = fileRename is not null };
        var dialog = new Window
        {
            Title = "Confirm Rename",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = $"Apply language-server rename edits in {changes.Count} file(s)? Changed files will be opened and left unsaved for review.",
                    TextWrapping = TextWrapping.Wrap
                },
                renameFile,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children =
                    {
                        Make("Apply Rename", true),
                        Make("Cancel", false)
                    }
                }
            }
        };
        await ShowWithTitleBar(dialog);
        return choice;

        Button Make(string text, bool accept)
        {
            var button = new Button { Content = text, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) =>
            {
                choice = !accept ? RenameChoice.Cancel
                    : renameFile.IsVisible && renameFile.IsChecked == true ? RenameChoice.RenameWithFile
                    : RenameChoice.Rename;
                dialog.Close();
            };
            return button;
        }
    }

    // ------------------------------------------------------- workspace replace

    public async Task<bool> ConfirmWorkspaceReplaceAsync(WorkspaceReplacePlan plan)
    {
        var confirmed = false;
        Window? dialog = null;
        dialog = new Window
        {
            Title = "Confirm Replace All",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"Replace {plan.MatchCount} occurrence(s) in {plan.Files.Count} file(s)?",
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = "Closed files will be saved immediately. Open documents will be changed in memory and remain unsaved.",
                        TextWrapping = TextWrapping.Wrap
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Children =
                        {
                            MakeButton("Replace All", accept: true),
                            MakeButton("Cancel", accept: false)
                        }
                    }
                }
            }
        };

        await ShowWithTitleBar(dialog);
        return confirmed;

        Button MakeButton(string text, bool accept)
        {
            var button = new Button { Content = text, MinWidth = 90 };
            button.Click += (_, _) =>
            {
                confirmed = accept;
                dialog?.Close();
            };
            return button;
        }
    }

    // ---------------------------------------------------------------- confirm

    public async Task<MoveChoice> ConfirmMoveAsync(string message, bool offerNamespaceUpdate)
    {
        var choice = MoveChoice.Cancel;
        var updateNamespaces = new CheckBox
        {
            Content = "Update namespaces and references",
            IsChecked = true
        };

        Window? dialog = null;
        var content = new StackPanel { Margin = new Thickness(16), Spacing = 12 };
        content.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        if (offerNamespaceUpdate)
            content.Children.Add(updateNamespaces);
        content.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { MakeButton("Move", accept: true), MakeButton("Cancel", accept: false) }
        });

        dialog = new Window
        {
            Title = "Move",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = content
        };
        await ShowWithTitleBar(dialog);
        return choice;

        Button MakeButton(string text, bool accept)
        {
            var button = new Button { Content = text, MinWidth = 90, IsDefault = accept, IsCancel = !accept };
            button.Click += (_, _) =>
            {
                choice = !accept ? MoveChoice.Cancel
                    : offerNamespaceUpdate && updateNamespaces.IsChecked == true ? MoveChoice.MoveAndUpdateNamespaces
                    : MoveChoice.Move;
                dialog?.Close();
            };
            return button;
        }
    }

    public async Task ShowMessageAsync(string title, string message)
    {
        Window? dialog = null;
        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true, IsCancel = true };
        ok.Click += (_, _) => dialog?.Close();
        dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 16,
                Children =
                {
                    new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { ok } }
                }
            }
        };
        await ShowWithTitleBar(dialog);
    }

    public Task<string?> WarnAsync(string title, string message, IReadOnlyList<string> choices, IReadOnlyList<string>? files = null)
        => new WarningWindow { Title = title, DataContext = new WarningViewModel(message, files ?? [], choices) }.ShowDialog<string?>(Owner);

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText)
        => await ChooseAsync(title, message, [confirmText]) is not null;

    public async Task<string?> ChooseAsync(string title, string message, IReadOnlyList<string> choices)
    {
        string? chosen = null;
        Window? dialog = null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var choice in choices)
            buttons.Children.Add(MakeButton(choice, choice));
        buttons.Children.Add(MakeButton("Cancel", null));
        dialog = new Window
        {
            Title = title,
            MinWidth = 440,
            SizeToContent = SizeToContent.WidthAndHeight, // wide enough for the buttons, however long their labels
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 16,
                Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 }, buttons }
            }
        };

        await ShowWithTitleBar(dialog);
        return chosen;

        Button MakeButton(string text, string? choice)
        {
            var button = new Button { Content = text, MinWidth = 90 };
            button.Click += (_, _) =>
            {
                chosen = choice;
                dialog?.Close();
            };
            return button;
        }
    }

    // ----------------------------------------------------------- text prompt

    public async Task<string?> PromptForTextAsync(string title, string placeholder, string acceptText = "OK", string initialText = "")
    {
        string? value = null;
        var textBox = new TextBox { PlaceholderText = placeholder, MinWidth = 360, Text = initialText };
        var dialog = new Window
        {
            Title = title,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        textBox.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            Accept();
        };
        var search = new Button { Content = acceptText, MinWidth = 80 };
        search.Click += (_, _) => Accept();
        var cancel = new Button { Content = "Cancel", MinWidth = 80 };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 12,
            Children =
            {
                textBox,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { search, cancel }
                }
            }
        };
        dialog.Opened += (_, _) =>
        {
            textBox.Focus();
            textBox.SelectAll();
        };
        await ShowWithTitleBar(dialog);
        return value;

        void Accept()
        {
            value = textBox.Text;
            dialog.Close();
        }
    }

    // --------------------------------------------------------------- pickers

    public async Task<string?> PickSaveFileAsync(string currentPath)
    {
        var folder = Path.GetDirectoryName(currentPath) is { Length: > 0 } directory
            ? await Owner.StorageProvider.TryGetFolderFromPathAsync(directory)
            : null;
        var file = await Owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save File As",
            SuggestedFileName = Path.GetFileName(currentPath),
            SuggestedStartLocation = folder,
            DefaultExtension = Path.GetExtension(currentPath).TrimStart('.'),
            ShowOverwritePrompt = true
        });
        return file?.TryGetLocalPath();
    }

    public async Task OpenContainingFolderAsync(string path)
    {
        var isFolder = Directory.Exists(path);
        if (OperatingSystem.IsWindows() && !isFolder && File.Exists(path))
        {
            // Explorer can open the folder with the file selected.
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            return;
        }

        var folder = isFolder ? path : Path.GetDirectoryName(path);
        if (folder is null || !Directory.Exists(folder))
            return;
        await Owner.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
    }

    public async Task OpenUrlAsync(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            await Owner.Launcher.LaunchUriAsync(uri);
    }

    public async Task<string?> PickFolderAsync()
    {
        var folders = await Owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Project Folder",
            AllowMultiple = false
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<string?> PickSolutionOrProjectAsync()
    {
        var files = await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Project or Solution",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Solutions and projects") { Patterns = ["*.sln", "*.slnx", "*.csproj"] },
                new FilePickerFileType("Solutions") { Patterns = ["*.sln", "*.slnx"] },
                new FilePickerFileType("C# projects") { Patterns = ["*.csproj"] }
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<IReadOnlyList<string>> PickProjectsAsync(string startFolder)
    {
        var files = await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add Existing Project",
            AllowMultiple = true,
            SuggestedStartLocation = await Owner.StorageProvider.TryGetFolderFromPathAsync(startFolder),
            FileTypeFilter = [new FilePickerFileType("Projects") { Patterns = ["*.csproj", "*.fsproj", "*.vbproj"] }]
        });
        return [.. files.Select(file => file.TryGetLocalPath()).OfType<string>()];
    }

    public async Task<IReadOnlyList<string>> PickFilesAsync(string title, string? startFolder = null)
    {
        var files = await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true,
            SuggestedStartLocation = startFolder is null ? null : await Owner.StorageProvider.TryGetFolderFromPathAsync(startFolder)
        });

        return [.. files.Select(file => file.TryGetLocalPath()).OfType<string>()];
    }

    // --------------------------------------------------------------- windows

    public Task ShowSettingsAsync(string? page = null, string? option = null)
        => new SettingsWindow(settings, page, option).ShowDialog(Owner);

    public async Task<IReadOnlyList<NewItemFile>?> AddNewItemAsync(string folder, string? workspaceRoot, string? templateName = null)
    {
        var viewModel = new AddNewItemViewModel(folder, workspaceRoot, templateName);
        var added = await new AddNewItemWindow { DataContext = viewModel }.ShowDialog<bool>(Owner);
        return added ? viewModel.Files : null;
    }

    public async Task ShowStartWindowAsync(StartViewModel start)
    {
        var window = new StartWindow { DataContext = start, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        void Close() => window.Close();
        start.Finished += Close;
        try
        {
            await window.ShowDialog(Owner);
        }
        finally
        {
            start.Finished -= Close;
        }
    }

    private AndroidEmulatorsWindow? _androidEmulators;

    public void ShowAndroidEmulators(AndroidEmulatorsViewModel viewModel)
    {
        if (_androidEmulators is { } open)
        {
            open.Activate();
            return;
        }
        _androidEmulators = new AndroidEmulatorsWindow { DataContext = viewModel };
        _androidEmulators.Closed += (_, _) => _androidEmulators = null;
        _androidEmulators.Show(Owner);
    }

    public Task<string?> NewEmulatorAsync(NewEmulatorViewModel viewModel)
        => new NewEmulatorWindow { DataContext = viewModel }.ShowDialog<string?>((Window?)_androidEmulators ?? Owner);

    public async Task<bool> EditEmulatorSettingsAsync(EmulatorSettingsViewModel viewModel)
        => await new EmulatorSettingsWindow { DataContext = viewModel }.ShowDialog<bool?>((Window?)_androidEmulators ?? Owner) == true;

    public async Task<string?> CloneRepositoryAsync(string defaultLocation)
    {
        var viewModel = new CloneRepositoryViewModel(defaultLocation, this);
        return await new CloneRepositoryWindow { DataContext = viewModel }.ShowDialog<string?>(Owner);
    }

    public async Task<bool> EditBreakpointSettingsAsync(BreakpointSettingsViewModel settings)
        => await new BreakpointSettingsWindow { DataContext = settings }.ShowDialog<bool>(Owner);

    public async Task<string?> NewProjectAsync(string defaultLocation)
    {
        var viewModel = new NewProjectViewModel(defaultLocation, this);
        return await new NewProjectWindow { DataContext = viewModel }.ShowDialog<string?>(Owner);
    }

    public async Task<string?> AddNewProjectAsync(string solution)
    {
        var viewModel = new NewProjectViewModel(Path.GetDirectoryName(solution)!, this, solution);
        return await new NewProjectWindow { DataContext = viewModel }.ShowDialog<string?>(Owner);
    }

    public async Task<PublishWizardResult?> ShowPublishWizardAsync(string projectPath, IReadOnlyList<string> targetFrameworks)
    {
        var viewModel = new PublishWizardViewModel(projectPath, targetFrameworks, _androidPasswords);
        var finished = await new PublishWizardWindow { DataContext = viewModel }.ShowDialog<bool>(Owner);
        return finished ? viewModel.Result : null;
    }

    /// <summary>The Android key passwords typed this session, so they're asked for once.</summary>
    private readonly AndroidPasswordMemory _androidPasswords = new();

    public async Task<AndroidPublishInput?> AskAndroidPublishAsync(string projectPath, PublishProfile profile)
    {
        var viewModel = new AndroidPublishViewModel(projectPath, profile, _androidPasswords);
        var accepted = await new AndroidPublishWindow { DataContext = viewModel }.ShowDialog<bool>(Owner);
        return accepted ? viewModel.Result : null;
    }

    public async Task<PublishProfile?> EditPublishProfileAsync(string projectPath, PublishProfile profile, IReadOnlyList<string> targetFrameworks)
    {
        var viewModel = new PublishSettingsViewModel(projectPath, profile, targetFrameworks, _androidPasswords);
        var saved = await new PublishSettingsWindow { DataContext = viewModel }.ShowDialog<bool>(Owner);
        return saved ? viewModel.Accept() : null;
    }
}
