using Avalonia.Controls;
using Avalonia.Interactivity;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>Breakpoint Settings; closes with true for OK (DataContext: <see cref="BreakpointSettingsViewModel"/>).</summary>
public partial class BreakpointSettingsWindow : Window
{
    public BreakpointSettingsWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            var box = DataContext is BreakpointSettingsViewModel { FocusLogMessage: true } ? LogMessageBox : ConditionBox;
            box.Focus();
            box.SelectAll();
        };
    }

    private void OnOkClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
