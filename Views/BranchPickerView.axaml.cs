using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>
/// The branch picker's keys and clicks: the filter box keeps the focus, Up/Down move through the list and Enter
/// picks, as in VS Code's quick pick; a click on a row picks it. DataContext: <see cref="GitViewModel"/>.
/// </summary>
public partial class BranchPickerView : UserControl
{
    public BranchPickerView()
    {
        InitializeComponent();
        Filter.AddHandler(KeyDownEvent, OnFilterKeyDown, RoutingStrategies.Tunnel);
        Rows.AddHandler(PointerReleasedEvent, OnRowReleased, RoutingStrategies.Tunnel);
    }

    private GitViewModel? ViewModel => DataContext as GitViewModel;

    /// <summary>Each time it opens: read the branches afresh and put the caret in the filter box.</summary>
    public async void Opened()
    {
        Dispatcher.UIThread.Post(() => Filter.Focus(), DispatcherPriority.Input);
        if (ViewModel is { } viewModel)
            await viewModel.LoadBranchPickerAsync();
        Rows.ScrollIntoView(0);
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;
        switch (e.Key)
        {
            case Key.Down:
            case Key.Up:
                viewModel.MoveBranchSelection(e.Key == Key.Down ? 1 : -1);
                if (viewModel.SelectedBranchRow is { } row)
                    Rows.ScrollIntoView(row);
                break;
            case Key.Enter:
                viewModel.ChooseBranchRowCommand.Execute(null);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnRowReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left
            || (e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: BranchPickerRow row })
            return;
        ViewModel?.ChooseBranchRowCommand.Execute(row);
    }
}
