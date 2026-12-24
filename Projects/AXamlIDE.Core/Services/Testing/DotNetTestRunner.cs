using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AXamlIDE.Services.Testing;

/// <summary>
/// Finds and runs a project's tests with <c>dotnet test</c> (VSTest):
/// discovery is <c>--list-tests</c>, a run writes a .trx results file (<see cref="TrxReader"/>). Both build the
/// project first. Every line dotnet prints goes to <see cref="OutputReceived"/> (build errors show up there).
/// </summary>
public sealed class DotNetTestRunner
{
    private const string ListHeading = "The following Tests are available:";

    /// <summary>A line of dotnet's output, on a background thread.</summary>
    public event Action<string>? OutputReceived;

    /// <summary>The project's tests, or null when it didn't build (or dotnet failed).</summary>
    public async Task<IReadOnlyList<TestCaseName>?> ListTestsAsync(string projectPath, string configuration, CancellationToken ct)
    {
        var lines = new List<string>();
        var exitCode = await DotNetProcess.RunAsync(
            Path.GetDirectoryName(projectPath)!,
            ["test", projectPath, "--list-tests", "--configuration", configuration],
            line =>
            {
                lines.Add(line);
                OutputReceived?.Invoke(line);
            },
            ct);
        return exitCode == 0 ? ParseTestList(lines) : null;
    }

    /// <summary>
    /// Run the project's tests (those matching <paramref name="filter"/>, see <see cref="TestFilter"/>; null = all).
    /// A failing test makes the exit code non-zero; the results say which.
    /// </summary>
    /// <param name="attachDebugger">
    /// Debug the run: the test host starts and waits for a debugger (VSTEST_HOST_DEBUG), and this is called with its
    /// process id to attach one. It returns false when it couldn't, and the waiting host is then ended (else it waits
    /// for ever). A project with several target frameworks has a host per framework, each asked for in turn.
    /// </param>
    public async Task<TestRunReport> RunAsync(string projectPath, string configuration, string? filter, CancellationToken ct,
        Func<int, Task<bool>>? attachDebugger = null)
    {
        var resultsFolder = Path.Combine(Path.GetTempPath(), "AXamlIDE", "TestResults", Guid.NewGuid().ToString("N"));
        List<string> arguments =
        [
            "test", projectPath, "--configuration", configuration,
            "--logger", "trx;LogFileName=results.trx", "--results-directory", resultsFolder
        ];
        if (filter is not null)
            arguments.AddRange(["--filter", filter]);

        // A line of the run's output: passed on, and with a debugged run, a waiting test host gets its debugger.
        void OnLine(string line)
        {
            OutputReceived?.Invoke(line);
            if (attachDebugger is not null && WaitingHostProcessId(line) is { } processId)
                _ = AttachAsync(attachDebugger, processId);
        }

        try
        {
            var exitCode = await DotNetProcess.RunAsync(
                Path.GetDirectoryName(projectPath)!, arguments, OnLine, ct,
                attachDebugger is null ? null : new Dictionary<string, string> { ["VSTEST_HOST_DEBUG"] = "1" });
            return new TestRunReport(exitCode, TrxReader.ReadFile(Path.Combine(resultsFolder, "results.trx")));
        }
        finally
        {
            try
            {
                if (Directory.Exists(resultsFolder))
                    Directory.Delete(resultsFolder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left in the temp folder; harmless.
            }
        }
    }

    private async Task AttachAsync(Func<int, Task<bool>> attachDebugger, int processId)
    {
        bool attached;
        try
        {
            attached = await attachDebugger(processId);
        }
        catch (Exception ex)
        {
            OutputReceived?.Invoke($"Couldn't attach the debugger to the test host: {ex.Message}");
            attached = false;
        }

        if (attached)
            return;
        try
        {
            using var host = Process.GetProcessById(processId);
            host.Kill();   // it would wait for a debugger for ever
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
    }

    /// <summary>
    /// The process id in the line a test host prints when it waits for a debugger (VSTEST_HOST_DEBUG=1):
    /// "Process Id: 12345, Name: dotnet". Null for any other line.
    /// </summary>
    public static int? WaitingHostProcessId(string line)
    {
        const string prefix = "Process Id:";
        var text = line.Trim();
        if (!text.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var number = text[prefix.Length..];
        var comma = number.IndexOf(',');
        if (comma >= 0)
            number = number[..comma];
        return int.TryParse(number.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id)
            ? id
            : null;
    }

    /// <summary>
    /// The names under "The following Tests are available:", one per indented line. A project that targets several
    /// frameworks lists each test once per framework; those are merged.
    /// </summary>
    public static IReadOnlyList<TestCaseName> ParseTestList(IEnumerable<string> lines)
    {
        var tests = new List<TestCaseName>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var inList = false;
        foreach (var line in lines)
        {
            if (line.Trim() == ListHeading)
            {
                inList = true;
                continue;
            }

            if (!inList)
                continue;
            if (line.Length == 0 || !char.IsWhiteSpace(line[0]))
            {
                inList = false;   // the list has ended (the next project's build output, a summary...)
                continue;
            }

            var name = line.Trim();
            if (name.Length > 0 && seen.Add(name))
                tests.Add(TestCaseName.Parse(name));
        }

        return tests;
    }
}
