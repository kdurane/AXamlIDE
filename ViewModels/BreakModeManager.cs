using AXamlIDE.Messages;
using AXamlIDE.Services.Dialogs;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Opens the Break Mode tab (<see cref="BreakModeDockable"/>) when the debugger stops with no source to show (the
/// editor shows the stop otherwise: RunViewModel goes to the line, ExceptionHelperController puts the card under it),
/// and closes it when the program runs on or the session ends.
/// </summary>
public sealed class BreakModeManager : IRecipient<DebugSnapshotChangedMessage>
{
    private readonly DockLayoutViewModel _docking;
    private readonly RunViewModel _run;
    private readonly IMessenger _messenger;
    private readonly IClipboardService _clipboard;
    private readonly IDialogService _dialogs;
    private BreakModeDockable? _page;

    public BreakModeManager(DockLayoutViewModel docking, RunViewModel run, IMessenger messenger, IClipboardService clipboard, IDialogService dialogs)
    {
        _docking = docking;
        _run = run;
        _messenger = messenger;
        _clipboard = clipboard;
        _dialogs = dialogs;
        messenger.RegisterAll(this);
    }

    public void Receive(DebugSnapshotChangedMessage message)
    {
        if (message.Snapshot is not { HasSourceToShow: false } stop)
        {
            _docking.ClosePage(BreakModeDockable.PageId);
            _page = null;
            return;
        }

        if (_page is null || !_docking.ShowPage(BreakModeDockable.PageId))
        {
            _page = new BreakModeDockable(_run.ContinueDebuggingCommand, _run.StopRunningProjectCommand);
            _docking.OpenPage(_page);
        }
        var page = _page;
        page.Show(stop, stop.Exception is { } exception
            ? new ExceptionHelperViewModel(exception, _messenger, _clipboard, _dialogs, () => page.ExceptionHelper = null)
            : null);
    }
}
