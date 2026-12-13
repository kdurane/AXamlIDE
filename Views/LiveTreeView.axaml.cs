using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>The Live Visual Tree tool panel. DataContext: <see cref="LiveTreeViewModel"/>.</summary>
public partial class LiveTreeView : UserControl
{
    public LiveTreeView()
    {
        InitializeComponent();
    }

    private LiveTreeViewModel? ViewModel => DataContext as LiveTreeViewModel;

    // The app is only asked anything while the panel is on screen.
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

    /// <summary>Double-click a control: to its XAML.</summary>
    private void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        var item = e.Source as TreeViewItem ?? (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>();
        if (item?.DataContext is LiveTreeNode node)
            ViewModel?.GoToXamlCommand.Execute(node);
    }
}
