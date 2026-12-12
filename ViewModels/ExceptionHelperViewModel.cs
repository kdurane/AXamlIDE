using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Services.Debugging;
using AXamlIDE.Services.Dialogs;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using AXamlIDE.Shell;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Visual Studio's Exception Helper (Views/ExceptionHelperView), shown at the line the debugger stopped on for an
/// exception:
///
///   (x) Exception User-Unhandled                         [x]
///   System.InvalidOperationException: 'Loading failed'
///   Show Call Stack | View Details | Copy Details
///   > Inner Exception (1)
///   Exception Settings...
/// </summary>
public sealed partial class ExceptionHelperViewModel(
    DebugExceptionInfo info, IMessenger messenger, IClipboardService clipboard, IDialogService dialogs, Action close) : ObservableObject
{
    public string Title => info.Title;

    /// <summary>Unhandled: the red cross (the program ends if you go on); thrown: the yellow warning.</summary>
    public bool IsUnhandled => info.IsUnhandled;

    public string TypeName => info.Exception.TypeName;

    /// <summary>After the type, the message in quotes as Visual Studio shows it (": 'Loading failed'"); empty when there's none.</summary>
    public string MessageAfterType => info.Exception.Message.Length == 0 ? "" : $": '{info.Exception.Message}'";

    /// <summary>The exceptions inside it, outermost first (InnerException, then its InnerException...).</summary>
    public IReadOnlyList<ExceptionHelperInner> InnerExceptions { get; } = Flatten(info.Exception.Inner).ToList();

    public bool HasInnerExceptions => InnerExceptions.Count > 0;

    public string InnerHeader => InnerExceptions.Count == 1 ? "Inner Exception" : $"Inner Exceptions ({InnerExceptions.Count})";

    [ObservableProperty]
    public partial bool IsInnerExpanded { get; set; }

    private static IEnumerable<ExceptionHelperInner> Flatten(IReadOnlyList<DebugExceptionDetails> inner)
        => inner.SelectMany(details => Flatten(details.Inner).Prepend(new ExceptionHelperInner(details.TypeName, details.Message)));

    /// <summary>Show Call Stack: the Debug tab's Call Stack section.</summary>
    [RelayCommand]
    private void ShowCallStack() => messenger.Send(new ShowToolTabMessage(ToolTab.CallStack));

    /// <summary>View Details: the exception object in the Watch window, to expand (Visual Studio opens QuickWatch).</summary>
    [RelayCommand]
    private void ViewDetails()
    {
        messenger.Send(new AddWatchMessage(info.EvaluateName));
        messenger.Send(new ShowToolTabMessage(ToolTab.Watch));
    }

    [RelayCommand]
    private async Task CopyDetails()
    {
        await clipboard.SetTextAsync(info.ToText());
        messenger.Send(new StatusMessage("Copied the exception's details."));
    }

    /// <summary>Exception Settings: when the debugger breaks on exceptions (Settings > Debugging).</summary>
    [RelayCommand]
    private void OpenExceptionSettings() => dialogs.ShowSettingsAsync("Debugging", "Break when any exception is thrown").Forget();

    [RelayCommand]
    private void Close() => close();
}

/// <summary>An inner exception's line in the helper.</summary>
public sealed record ExceptionHelperInner(string TypeName, string Message)
{
    public string MessageAfterType => Message.Length == 0 ? "" : $": '{Message}'";
}
