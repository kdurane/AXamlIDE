using System;
using System.Diagnostics;
using System.Threading;
using AXamlIDE.Services.Diagnostics;
using Avalonia.Threading;

namespace AXamlIDE.Views;

/// <summary>
/// Notices when the UI thread is stuck: a background thread asks it for a no-op every 100 ms and, when that takes
/// longer than <see cref="Threshold"/> to run, tells <see cref="PerfTimeline.UiBlocked"/> when and for how long, so
/// get_timings and the timings log show each freeze beside the milestones (projects read, Roslyn loaded...). Costs
/// one tiny dispatcher job per tick. Started for the whole app by <see cref="Install"/> (App).
/// </summary>
public static class UiStallWatcher
{
    /// <summary>Shorter waits aren't reported (a frame or two of layout is normal).</summary>
    private static readonly TimeSpan Threshold = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);

    private static Thread? _thread;

    public static void Install()
    {
        if (_thread is not null)
            return;
        _thread = new Thread(Watch) { IsBackground = true, Name = "UI stall watcher", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private static void Watch()
    {
        using var answered = new ManualResetEventSlim();
        while (true)
        {
            Thread.Sleep(Tick);
            answered.Reset();
            var asked = DateTime.UtcNow;
            var clock = Stopwatch.StartNew();
            // Send: the highest priority, so this measures the thread being busy, not a queue of ordinary work.
            Dispatcher.UIThread.Post(() => answered.Set(), DispatcherPriority.Send);
            answered.Wait();
            if (clock.Elapsed > Threshold)
                PerfTimeline.UiBlocked(asked, clock.Elapsed);
        }
    }
}
