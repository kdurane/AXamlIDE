using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using AXamlIDE.Shell;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>
/// New Emulator; closes with the created AVD's name, or null (DataContext: <see cref="NewEmulatorViewModel"/>).
/// Closing it mid-download stops the download.
/// </summary>
public partial class NewEmulatorWindow : Window
{
    public NewEmulatorWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Opened += (_, _) => ViewModel?.LoadAsync().Forget();
        Closing += (_, _) => ViewModel?.CancelWork();
    }

    private NewEmulatorViewModel? ViewModel => DataContext as NewEmulatorViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (ViewModel is { } viewModel)
            viewModel.Done += name => Close(name);
    }

    /// <summary>Cancel: stop the download if one is going, else close.</summary>
    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.CancelWork() != true)
            Close(null);
    }
}
