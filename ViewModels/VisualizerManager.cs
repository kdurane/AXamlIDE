using System.Collections.Generic;
using System.Linq;
using AXamlIDE.Messages;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Editor;
using AXamlIDE.Shell;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Opens debugger visualizers (<see cref="VisualizeDebugValueMessage"/>, from the magnifier in DataTips, Locals and
/// Watch) as tabs: one per expression, read again when asked again. Marks them stale when the debuggee moves on,
/// and closes them when debugging stops.
/// </summary>
public sealed class VisualizerManager : IRecipient<VisualizeDebugValueMessage>, IRecipient<DebugSessionChangedMessage>
{
    private readonly DockLayoutViewModel _docking;
    private readonly IClipboardService _clipboard;
    private readonly ExcelService _excel;
    private readonly Dictionary<string, VisualizerDockable> _open = [];

    public VisualizerManager(DockLayoutViewModel docking, DebugSnapshotTracker debug, IClipboardService clipboard, ExcelService excel, IMessenger messenger)
    {
        _docking = docking;
        _clipboard = clipboard;
        _excel = excel;
        messenger.RegisterAll(this);
        docking.TabRemoved += tab =>
        {
            if (tab is VisualizerDockable page && _open.TryGetValue(page.Id, out var open) && ReferenceEquals(open, page))
                _open.Remove(page.Id);   // closed: let its rows go
        };
        debug.Changed += () =>
        {
            foreach (var page in _open.Values)
                page.IsStale = true;
        };
    }

    public void Receive(VisualizeDebugValueMessage message)
    {
        var expression = message.Value.Expression ?? message.Value.Name;
        var id = VisualizerDockable.IdFor(expression);
        if (!_open.TryGetValue(id, out var page) || !_docking.ShowPage(id))
        {
            page = new VisualizerDockable(expression, _clipboard, _excel);
            _open[id] = page;
            _docking.OpenPage(page);
        }
        page.RequestFocus();
        page.LoadAsync(message.Value, message.Provider).Forget();
    }

    /// <summary>Debugging stopped: the values can't be read again, so their tabs close (VS's visualizers go with the session too).</summary>
    public void Receive(DebugSessionChangedMessage message)
    {
        if (message.IsDebugging)
            return;
        foreach (var id in _open.Keys.ToList())
            _docking.ClosePage(id);
        _open.Clear();
    }
}
