using System.Threading.Tasks;
using AXamlIDE.Messages;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

public partial class RunViewModel
{
    /// <summary>
    /// Debug &gt; Apply XAML Changes (Alt+F10, VS's Hot Reload key) and the top bar's flame button: sends the active
    /// .axaml file to the running app without saving it. Saving does the same by itself (XamlHotReloadService).
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private Task ApplyXamlChangesAsync()
    {
        if (Services.Preview.XamlHotReloadService.IsXaml(_documents.Active))
            return _hotReload.ApplyAsync(_documents.Active!);
        _messenger.Send(new StatusMessage("XAML Hot Reload: open the .axaml file to apply first."));
        return Task.CompletedTask;
    }
}
