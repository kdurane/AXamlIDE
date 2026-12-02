using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Services.Debugging;
using AXamlIDE.Services.Editor;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>
/// The Debug Console's input line (Views/ConsoleView), as VS Code's Debug Console and Visual Studio's Immediate
/// window: while paused, Enter evaluates the expression in the frame being looked at (DAP's "repl" context, so
/// assignments and method calls run) and writes "> expression" and the result to the console. Up and Down go
/// through what was evaluated before. Locals, Watch and the inline values are read again afterwards, in case the
/// expression changed something.
/// </summary>
public sealed partial class DebugConsoleInputViewModel : ObservableObject
{
    private readonly DebugSnapshotTracker _snapshots;
    private readonly IMessenger _messenger;
    private readonly Action<string> _write;
    private readonly List<string> _history = [];
    private int _historyIndex;   // == _history.Count: past the newest (the line being typed)

    /// <param name="write">Adds a line to the console's output.</param>
    public DebugConsoleInputViewModel(DebugSnapshotTracker snapshots, IMessenger messenger, Action<string> write)
    {
        _snapshots = snapshots;
        _messenger = messenger;
        _write = write;
        snapshots.Changed += () =>
        {
            OnPropertyChanged(nameof(CanEvaluate));
            OnPropertyChanged(nameof(Hint));
            EvaluateCommand.NotifyCanExecuteChanged();
        };
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EvaluateCommand))]
    public partial string Text { get; set; } = "";

    /// <summary>Paused: there's a frame to evaluate in.</summary>
    public bool CanEvaluate => _snapshots.Values is not null;

    /// <summary>The input's watermark.</summary>
    public string Hint => CanEvaluate
        ? "Evaluate an expression in the current frame (Enter; Up and Down for earlier ones)"
        : "Pause the program (a breakpoint, or Pause) to evaluate expressions here";

    private bool CanRun => CanEvaluate && Text.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task EvaluateAsync()
    {
        if (_snapshots.Values is not { } values)
            return;
        var expression = Text.Trim();
        Text = "";
        if (_history.Count == 0 || _history[^1] != expression)
            _history.Add(expression);
        _historyIndex = _history.Count;

        _write("> " + expression);
        DebugValue value;
        try
        {
            value = await values.EvaluateAsync(expression, "repl");
        }
        catch (Exception ex) when (ex is DebugAdapterException or InvalidOperationException or TimeoutException)
        {
            _write("  " + ex.Message);
            return;
        }
        _write(value.Kind == DebugValueKind.Error
            ? "  " + value.Display
            : "  " + value.Display + (value.Type is { Length: > 0 } type ? "  {" + type + "}" : ""));
        if (value.Kind != DebugValueKind.Error)
            _messenger.Send(new DebugValuesEditedMessage());   // it may have changed something: Locals, Watch, inline values re-read
    }

    /// <summary>Up: the expression before the one shown.</summary>
    [RelayCommand]
    private void HistoryBack()
    {
        if (_historyIndex == 0 || _history.Count == 0)
            return;
        Text = _history[--_historyIndex];
    }

    /// <summary>Down: the one after it, then back to an empty line.</summary>
    [RelayCommand]
    private void HistoryForward()
    {
        if (_historyIndex >= _history.Count)
            return;
        _historyIndex++;
        Text = _historyIndex == _history.Count ? "" : _history[_historyIndex];
    }
}
