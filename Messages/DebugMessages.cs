using AXamlIDE.Services.Debugging;

namespace AXamlIDE.Messages;

/// <summary>Open the visualizer for a value (a collection's table, a string's text). Handled by VisualizerManager.</summary>
public sealed record VisualizeDebugValueMessage(DebugValue Value, DebugValueProvider Provider);

/// <summary>Add an expression to the Watch window (DataTip / Locals / editor "Add Watch"). Handled by WatchViewModel.</summary>
public sealed record AddWatchMessage(string Expression);

/// <summary>A debug session started or ended. DockLayoutViewModel adds or removes the side bar's Debug tab.</summary>
public sealed record DebugSessionChangedMessage(bool IsDebugging);

/// <summary>The program being debugged has started, as this process. DiagnosticsViewModel graphs its memory and CPU.</summary>
public sealed record DebuggeeStartedMessage(int ProcessId);

/// <summary>A value was changed in a debugger view; the others re-read theirs.</summary>
public sealed record DebugValuesEditedMessage;

/// <summary>The editor's right-click Run to Cursor (or with <paramref name="Force"/>, Force Run to Cursor): RunViewModel does it.</summary>
public sealed record RunToCursorMessage(bool Force);

/// <summary>The editor's right-click Set Next Statement, at the caret's line: RunViewModel does it.</summary>
public sealed record SetNextStatementMessage;
