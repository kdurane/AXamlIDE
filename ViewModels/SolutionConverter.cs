using System;
using System.IO;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Workspace;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>
/// "Convert to .slnx" (the solution's right-click menu and the File menu), as Visual Studio's "Save As .slnx":
/// <c>dotnet sln migrate</c> writes the .slnx beside the .sln, the IDE reopens the solution from it (asking about
/// unsaved changes as any reopen does; the session is kept per folder, so the tabs come back), and only then is the
/// old .sln moved to the trash, if asked for, with Rider's settings files renamed to follow it. If the reopen is
/// cancelled, both files stay.
/// </summary>
public sealed partial class SolutionConverter(
    WorkspaceViewModel workspace,
    StartViewModel start,
    IDialogService dialogs,
    IMessenger messenger)
{
    private const string ConvertAndTrash = "Convert and Move .sln to Trash";
    private const string ConvertAndKeep = "Convert and Keep .sln";

    /// <summary>Close what's open and open the path (MainWindowViewModel.OpenWorkspaceAsync); false if cancelled.</summary>
    public Func<string, Task<bool>>? OpenWorkspace { get; set; }

    [RelayCommand]
    private async Task Convert()
    {
        if (workspace.SolutionPath is not { } solution || !Path.GetExtension(solution).Equals(".sln", StringComparison.OrdinalIgnoreCase))
        {
            messenger.Send(new StatusMessage(workspace.SolutionPath is { } open
                ? $"{Path.GetFileName(open)} is already a .slnx solution."
                : "Open a .sln solution to convert it to .slnx."));
            return;
        }
        if (OpenWorkspace is null)
            return;

        var name = Path.GetFileName(solution);
        var target = SolutionEditor.SlnxPathFor(solution);
        var choice = await dialogs.ChooseAsync("Convert to .slnx",
            $"Convert {name} to {Path.GetFileName(target)}, the newer XML solution format?\n\n" +
            "It lists the same projects and folders, without the GUIDs. Visual Studio, Rider and dotnet all open it. " +
            "The solution is reopened from the new file.",
            [ConvertAndTrash, ConvertAndKeep]);
        if (choice is null)
            return;

        messenger.Send(new StatusMessage($"Converting {name} to .slnx..."));
        if (await SolutionEditor.MigrateToSlnxAsync(solution) is { } error)
        {
            messenger.Send(new StatusMessage($"Couldn't convert {name}: {error}"));
            return;
        }

        if (!await OpenWorkspace(target))
        {
            messenger.Send(new StatusMessage($"Wrote {Path.GetFileName(target)} beside {name}; open it when you're ready."));
            return;
        }

        if (choice != ConvertAndTrash)
        {
            messenger.Send(new StatusMessage($"Converted to {Path.GetFileName(target)}. {name} is still there."));
            return;
        }

        SolutionEditor.MoveCompanionFiles(solution, target);
        if (await Task.Run(() => FileOperations.TryMoveToTrash(solution)))
        {
            start.RecentRenamed(solution, target);
            messenger.Send(new StatusMessage($"Converted to {Path.GetFileName(target)}; {name} is in the trash."));
        }
        else
            messenger.Send(new StatusMessage($"Converted to {Path.GetFileName(target)}. There's no trash here, so {name} was left; delete it yourself."));
    }
}
