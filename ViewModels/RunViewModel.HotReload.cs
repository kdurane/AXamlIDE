using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Services.Preview;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

public partial class RunViewModel
{
    /// <summary>
    /// Debug &gt; Hot Reload (Alt+F10, VS's key) and the top bar's flame button: sends the active file's changes to the
    /// running app without saving: an .axaml file through XAML hot reload (Run or Debug), a .cs file through C# hot
    /// reload (Run only). Saving does the same by itself.
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private Task HotReloadAsync()
    {
        var document = _documents.Active;
        if (XamlHotReloadService.IsXaml(document))
            return _hotReload.ApplyAsync(document!);
        if (CSharpHotReloadService.IsCSharp(document))
        {
            if (IsDebugging)
            {
                _messenger.Send(new StatusMessage("C# Hot Reload works under Run (Start Without Debugging), not while debugging: restart to see C# changes."));
                return Task.CompletedTask;
            }
            return _codeReload.ApplyAsync();
        }
        _messenger.Send(new StatusMessage("Hot Reload: open the .axaml or .cs file to apply first."));
        return Task.CompletedTask;
    }
}
