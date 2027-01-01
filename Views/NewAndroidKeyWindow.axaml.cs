using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>New signing key; closes with the key made, or null (DataContext: <see cref="NewAndroidKeyViewModel"/>).</summary>
public partial class NewAndroidKeyWindow : Window
{
    public NewAndroidKeyWindow()
    {
        InitializeComponent();
        Opened += (_, _) => PasswordBox.Focus();   // the rest is filled in already
        Closing += (_, _) => ViewModel?.Cancel();
    }

    private NewAndroidKeyViewModel? ViewModel => DataContext as NewAndroidKeyViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (ViewModel is { } viewModel)
            viewModel.Done += key => Close(key);
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "New keystore",
            SuggestedFileName = Path.GetFileName(viewModel.KeyStore),
            DefaultExtension = "keystore"
        });
        if (file?.TryGetLocalPath() is { } path)
            viewModel.KeyStore = path;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
