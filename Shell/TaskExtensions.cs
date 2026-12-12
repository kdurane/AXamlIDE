using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace AXamlIDE.Shell;

public static class TaskExtensions
{
    /// <summary>
    /// Start-and-leave work (a request the editor doesn't wait for, a refresh): instead of `_ = task`. If it fails,
    /// the exception is thrown again on the UI thread, where App's handler logs it and says so in the status bar, at
    /// once (a discarded task's failure would only reach the crash log when the garbage collector found it, if at all).
    /// Being cancelled isn't a failure.
    /// </summary>
    public static void Forget(this Task task)
    {
        if (task.IsCompletedSuccessfully)
            return;
        task.ContinueWith(static failed => Report(failed.Exception!), CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static void Report(AggregateException failure)
    {
        var exception = failure.InnerExceptions.Count == 1 ? failure.InnerExceptions[0] : failure;
        if (exception is OperationCanceledException)
            return;
        Dispatcher.UIThread.Post(() => ExceptionDispatchInfo.Throw(exception));
    }
}
