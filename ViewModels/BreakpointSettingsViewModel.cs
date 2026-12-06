using AXamlIDE.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Visual Studio's Breakpoint Settings for one breakpoint (the margin's Conditions... and Actions...): a condition
/// that must be true, a hit count, and a message to log. With a message it's a tracepoint (DAP's logpoint): it
/// prints the message, {expressions} filled in, and goes on instead of stopping.
/// </summary>
/// <param name="location">"OrdersViewModel.cs, line 57", for the heading.</param>
/// <param name="breakpoint">What it has now.</param>
/// <param name="logNote">Why a message won't be logged by the debugger that would run (netcoredbg), or null.</param>
public sealed partial class BreakpointSettingsViewModel(string location, BreakpointInfo breakpoint, string? logNote = null) : ObservableObject
{
    public string Location { get; } = location;

    /// <summary>C#, e.g. order.Total > 100; empty for none.</summary>
    [ObservableProperty] public partial string Condition { get; set; } = breakpoint.Condition ?? "";

    /// <summary>"5" (the 5th hit), "&gt;= 5", "% 5" (every 5th); empty for every hit.</summary>
    [ObservableProperty] public partial string HitCondition { get; set; } = breakpoint.HitCondition ?? "";

    /// <summary>The tracepoint's message; empty for a breakpoint that stops.</summary>
    [ObservableProperty] public partial string LogMessage { get; set; } = breakpoint.LogMessage ?? "";

    public string? LogNote { get; } = logNote;

    public bool HasLogNote => LogNote is not null;

    /// <summary>Opened for Actions... or Insert Tracepoint...: the message box gets the focus.</summary>
    public bool FocusLogMessage { get; init; }
}
