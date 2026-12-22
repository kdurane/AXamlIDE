using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AXamlIDE.Services.Navigation;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

/// <summary>
/// The navigation bar (DataContext: <see cref="OutlineViewModel"/>). Its drop-downs' selection follows the caret, so
/// a selection change alone isn't a request to go anywhere: only a pick is (a click on an entry, or Enter, in the open
/// list), and it goes there even when it's the entry already selected.
/// </summary>
public partial class NavigationBarView : UserControl
{
    public NavigationBarView()
    {
        InitializeComponent();
        GoOnPick(TypeCombo);
        GoOnPick(MemberCombo);
    }

    private void GoOnPick(ComboBox combo)
    {
        var picked = false;
        combo.DropDownOpened += (_, _) => picked = false;
        // Tunnel: the ComboBox handles both itself before they'd bubble up to here.
        combo.AddHandler(PointerReleasedEvent, (_, e) =>
            picked |= e.Source is Visual source && source.FindAncestorOfType<ComboBoxItem>(includeSelf: true) is not null,
            RoutingStrategies.Tunnel);
        combo.AddHandler(KeyDownEvent, (_, e) => picked |= combo.IsDropDownOpen && e.Key == Key.Enter, RoutingStrategies.Tunnel);
        combo.DropDownClosed += (_, _) =>
        {
            if (picked && DataContext is OutlineViewModel viewModel && combo.SelectedItem is OutlineNode node)
                viewModel.NavigateTo(node);
            picked = false;
        };
    }
}
