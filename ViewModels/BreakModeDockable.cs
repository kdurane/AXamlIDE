using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using AXamlIDE.Services.Debugging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Visual Studio's Break Mode tab (Views/BreakModeView): the debugger stopped where there's no code of yours to show,
/// e.g. an exception thrown in framework code from a binding, or Pause while the app sits in its message loop.
/// Without it the stop would show nowhere but the Console. It carries the Exception Helper and the stack, and goes
/// when the program runs on. Opened, refreshed and closed by BreakModeManager; there's only ever one.
/// </summary>
public sealed partial class BreakModeDockable : PageDockable
{
    public const string PageId = "debug:break-mode";

    public BreakModeDockable(ICommand continueCommand, ICommand stopCommand)
    {
        Id = PageId;
        Title = "Break Mode";
        CanPin = false;
        ContinueCommand = continueCommand;
        StopCommand = stopCommand;
    }

    public ICommand ContinueCommand { get; }
    public ICommand StopCommand { get; }

    /// <summary>Why there's nothing to show, worded as Visual Studio does.</summary>
    [ObservableProperty] public partial string Explanation { get; set; } = "";

    /// <summary>The exception it stopped on; null for another stop, or once its card is closed.</summary>
    [ObservableProperty] public partial ExceptionHelperViewModel? ExceptionHelper { get; set; }

    /// <summary>The stopped thread's frames, top first (their method names: none has a file to open).</summary>
    [ObservableProperty] public partial IReadOnlyList<string> Frames { get; set; } = [];

    /// <summary>Show this stop (a new one replaces the last).</summary>
    public void Show(StopSnapshot stop, ExceptionHelperViewModel? exceptionHelper)
    {
        Explanation = stop.Exception is not null
            ? "Your app has entered a break state, but there is no code to show because the exception was thrown in external code (typically system or framework code)."
            : "Your app has entered a break state, but there is no code to show because all threads were executing external code (typically system or framework code).";
        ExceptionHelper = exceptionHelper;
        Frames = [.. stop.Frames.Select(frame => frame.Name)];
    }

    public override void Dispose()
    {
    }
}
