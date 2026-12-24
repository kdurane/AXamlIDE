using Avalonia.Controls;
using Avalonia.Interactivity;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>
/// The Android Emulators window (DataContext: <see cref="AndroidEmulatorsViewModel"/>): follows the emulators while
/// it's open, and stops when it closes (the emulators keep running).
/// </summary>
public partial class AndroidEmulatorsWindow : Window
{
    public AndroidEmulatorsWindow()
    {
        InitializeComponent();
        Opened += (_, _) => (DataContext as AndroidEmulatorsViewModel)?.Activate();
        Closed += (_, _) => (DataContext as AndroidEmulatorsViewModel)?.Deactivate();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
