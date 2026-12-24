using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>An emulator's Edit Settings; closes with true once saved (DataContext: <see cref="EmulatorSettingsViewModel"/>).</summary>
public partial class EmulatorSettingsWindow : Window
{
    public EmulatorSettingsWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is EmulatorSettingsViewModel viewModel)
            viewModel.Saved += () => Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
