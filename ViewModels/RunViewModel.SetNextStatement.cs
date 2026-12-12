using System;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Services.Lsp;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using AXamlIDE.Shell;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Visual Studio's Set Next Statement (Ctrl+Shift+F10): while paused, the caret's line becomes the next to run, in
/// the same method, skipping or repeating code without running anything in between. Only debuggers that can move
/// the instruction pointer (SharpDbg: DebugCapabilities.GotoTargets); the adapter then reports a stop at the new line,
/// which refreshes the arrow and the values as any stop does.
/// </summary>
public partial class RunViewModel : IRecipient<SetNextStatementMessage>
{
    /// <summary>Paused, under a debugger that can do it.</summary>
    public bool CanSetNextStatement => IsDebugStopped && _debugSession?.Capabilities.GotoTargets == true;

    [RelayCommand(CanExecute = nameof(CanSetNextStatement))]
    private async Task SetNextStatementAsync()
    {
        if (_debugSession is not { } session || !CanSetNextStatement)
            return;
        if (_documents.Active is not { LanguageId: LanguageIds.CSharp } document)
        {
            ShowStatus("Set Next Statement moves to a line of C#: put the caret there first.");
            return;
        }
        var offset = Math.Clamp(document.CaretOffset, 0, document.Document.TextLength);
        var line = document.Document.GetLineByOffset(offset).LineNumber;
        try
        {
            if (await session.GoToLineAsync(_stoppedThreadId, document.Path, line) is { } problem)
                ShowStatus($"Couldn't set the next statement: {problem}");
        }
        catch (Exception ex)
        {
            ShowStatus($"Couldn't set the next statement: {ex.Message}");
        }
    }

    /// <summary>The editor's right-click menu.</summary>
    public void Receive(SetNextStatementMessage message)
    {
        if (SetNextStatementCommand.CanExecute(null))
            SetNextStatementCommand.ExecuteAsync(null).Forget();
    }
}
