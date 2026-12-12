using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>The Hierarchy tool panel (call and type hierarchy). DataContext: <see cref="HierarchyViewModel"/>.</summary>
public partial class HierarchyView : UserControl
{
    public HierarchyView()
    {
        InitializeComponent();
    }

    private HierarchyViewModel? ViewModel => DataContext as HierarchyViewModel;

    /// <summary>Double-click a row: to the call (or the declaration, for the root and types).</summary>
    private void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        var item = e.Source as TreeViewItem ?? (e.Source as Avalonia.Visual)?.FindAncestorOfType<TreeViewItem>();
        if (item?.DataContext is HierarchyNode node)
            ViewModel?.OpenCommand.Execute(node);
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { SelectedNode: { } node } viewModel)
        {
            viewModel.OpenCommand.Execute(node);
            e.Handled = true;
        }
    }

    /// <summary>A click on a call site goes there; the selection is cleared so the same one can be clicked again.</summary>
    private void OnCallSiteSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (CallSites.SelectedItem is not HierarchyCallSite site)
            return;
        ViewModel?.OpenCallSiteCommand.Execute(site);
        CallSites.SelectedItem = null;
    }
}
