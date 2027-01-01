using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using AXamlIDE.Shell;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>Asked before an Android publish; closes with true to go ahead (DataContext: <see cref="AndroidPublishViewModel"/>).</summary>
public partial class AndroidPublishWindow : Window
{
    public AndroidPublishWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            PasswordBox.Focus();
            if (!Design.IsDesignMode)   // the designer's sample is filled in already
                ViewModel?.LoadAsync().Forget();
        };
        Closing += (_, _) => ViewModel?.Cancel();
    }

    private AndroidPublishViewModel? ViewModel => DataContext as AndroidPublishViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (ViewModel is { } viewModel)
            viewModel.Accepted += () => Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
