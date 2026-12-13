using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>The Resources tool panel. DataContext: <see cref="ResourcesViewModel"/>.</summary>
public partial class ResourcesView : UserControl
{
    public ResourcesView()
    {
        InitializeComponent();
    }

    private ResourcesViewModel? ViewModel => DataContext as ResourcesViewModel;

    // The panel follows the active tab only while it's on screen.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ViewModel?.IsShown = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ViewModel?.IsShown = false;
    }

    /// <summary>
    /// One list per file: picking a row in one makes it the panel's selection and clears the others (a shared
    /// binding would have the other lists write null back).
    /// </summary>
    private void OnRowSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: ResourceItem item } list || ViewModel is not { } viewModel)
            return;
        viewModel.SelectedItem = item;
        foreach (var other in this.GetVisualDescendants().OfType<ListBox>())
            if (!ReferenceEquals(other, list))
                other.SelectedItem = null;
    }

    /// <summary>Double-click a row: {DynamicResource Key} at the editor's caret.</summary>
    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        var row = e.Source as ListBoxItem ?? (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>();
        if (row?.DataContext is ResourceItem item)
            ViewModel?.InsertDynamicCommand.Execute(item);
    }

    private void OnRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { SelectedItem: { } item } viewModel)
            return;
        switch (e.Key)
        {
            case Key.Enter:
                viewModel.InsertDynamicCommand.Execute(item);
                e.Handled = true;
                break;
            case Key.F12:
                viewModel.GoToDefinitionCommand.Execute(item);
                e.Handled = true;
                break;
        }
    }
}
