using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Services.Debugging;
using AXamlIDE.Services.Lsp;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using AXamlIDE.Shell;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Visual Studio's Run to Cursor (Ctrl+F10) and Force Run to Cursor: go on (or start debugging) and stop at the
/// caret's line. The adapters have no request for it, so it's a breakpoint of our own on that line, taken out again
/// at the next stop, whatever stopped it (VS gives up the same way when a breakpoint is hit first). Force also takes
/// every other breakpoint out until then, so nothing stops it on the way.
/// </summary>
public partial class RunViewModel : IRecipient<RunToCursorMessage>
{
    /// <summary>Where Run to Cursor is going, until the next stop (or the session's end).</summary>
    private sealed record RunToCursorTarget(string Path, int Line, bool Force);

    private RunToCursorTarget? _runToCursor;

    private bool CanRunToCursor => !IsDebugging || IsDebugStopped;

    [RelayCommand(CanExecute = nameof(CanRunToCursor))]
    private Task RunToCursorAsync() => GoToCursorAsync(force: false);

    [RelayCommand(CanExecute = nameof(CanRunToCursor))]
    private Task ForceRunToCursorAsync() => GoToCursorAsync(force: true);

    /// <summary>The editor's right-click menu.</summary>
    public void Receive(RunToCursorMessage message)
    {
        var command = message.Force ? ForceRunToCursorCommand : RunToCursorCommand;
        if (command.CanExecute(null))
            command.ExecuteAsync(null).Forget();
    }

    private async Task GoToCursorAsync(bool force)
    {
        if (_documents.Active is not { LanguageId: LanguageIds.CSharp } document)
        {
            ShowStatus("Run to Cursor stops at a line of C#: put the caret there first.");
            return;
        }
        var offset = Math.Clamp(document.CaretOffset, 0, document.Document.TextLength);
        _runToCursor = new RunToCursorTarget(document.Path, document.Document.GetLineByOffset(offset).LineNumber, force);

        if (!IsDebugging)
        {
            await StartDebuggingCommand.ExecuteAsync(null);   // its first breakpoints include the target (WithRunToCursor)
            if (!IsDebugging)
                _runToCursor = null;   // didn't start (cancelled, the build failed)
            return;
        }
        if (_debugSession is not { } session || !IsDebugStopped)
            return;
        foreach (var (path, breakpoints) in WithRunToCursor(AllBreakpoints()))
            await UpdateDebugBreakpointsAsync(session, path, breakpoints);
        await ContinueDebuggingCommand.ExecuteAsync(null);
    }

    /// <summary>
    /// The breakpoints to give the debugger while running to the cursor: the target's line added to its file's (all
    /// of them emptied but that one, when forced). Unchanged when there's no Run to Cursor going on.
    /// </summary>
    private Dictionary<string, IReadOnlyList<SourceBreakpoint>> WithRunToCursor(Dictionary<string, IReadOnlyList<SourceBreakpoint>> breakpoints)
    {
        if (_runToCursor is not { } target)
            return breakpoints;
        var result = breakpoints.ToDictionary(
            entry => entry.Key, entry => target.Force ? [] : entry.Value, PathComparer);
        var inFile = result.GetValueOrDefault(target.Path) ?? [];
        result[target.Path] = inFile.Any(breakpoint => breakpoint.Line == target.Line)
            ? inFile
            : [.. inFile, new SourceBreakpoint(target.Line)];
        return result;
    }

    /// <summary>A stop (or the end) after Run to Cursor: give the debugger back the real breakpoints.</summary>
    private void EndRunToCursor()
    {
        if (_runToCursor is not { } target)
            return;
        _runToCursor = null;
        if (_debugSession is not { } session)
            return;
        var paths = AllBreakpoints().Keys.Append(target.Path).Distinct(PathComparer);
        foreach (var path in paths)
            UpdateDebugBreakpointsAsync(session, path, BreakpointsFor(path)).Forget();
    }
}
