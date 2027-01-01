using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>
/// An Android profile's package and key (DataContext: <see cref="AndroidSigningViewModel"/>). Code-behind runs the
/// file picker and the New signing key dialog, owned by the window this is in.
/// </summary>
public partial class AndroidSigningView : UserControl
{
    public AndroidSigningView() => InitializeComponent();

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AndroidSigningViewModel viewModel || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the keystore",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Keystores") { Patterns = ["*.keystore", "*.jks", "*.p12", "*.pfx"] },
                FilePickerFileTypes.All
            ]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } file)
            viewModel.KeyStore = file;
    }

    private async void OnNewKeyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AndroidSigningViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var dialog = new NewAndroidKeyWindow { DataContext = new NewAndroidKeyViewModel(viewModel.AppName) };
        if (await dialog.ShowDialog<NewAndroidKey?>(owner) is { } key)
            viewModel.UseNewKey(key);
    }
}
