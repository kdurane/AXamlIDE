using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace AXamlIDE.Services.Running;

public sealed class DotNetProjectRunner : IDisposable
{
    private volatile Process? _activeProcess;

    public event Action<string, bool>? OutputReceived;

    /// <param name="configuration">"Debug" or "Release" (dotnet's <c>--configuration</c>).</param>
    public Task<int> BuildAsync(string projectPath, string configuration)
        => ExecuteAsync(projectPath, ["build", projectPath, "--configuration", configuration], isRun: false);

    /// <summary>Rebuild: build everything again, ignoring what's up to date (<c>--no-incremental</c>).</summary>
    public Task<int> RebuildAsync(string projectPath, string configuration)
        => ExecuteAsync(projectPath, ["build", projectPath, "--configuration", configuration, "--no-incremental"], isRun: false);

    /// <summary>Clean: delete the build output of this configuration (<c>dotnet clean</c>).</summary>
    public Task<int> CleanAsync(string projectPath, string configuration)
        => ExecuteAsync(projectPath, ["clean", projectPath, "--configuration", configuration], isRun: false);

    /// <summary><c>dotnet publish</c> with these arguments (PublishCommandLine's); output goes with the build's.</summary>
    public Task<int> PublishAsync(string projectPath, IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment = null)
        => ExecuteAsync(projectPath, arguments, isRun: false, environment);

    /// <summary>Android: build, install on the device and start (AndroidDeploy's command line and environment).</summary>
    public Task<int> DeployAsync(string projectPath, IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> environment)
        => ExecuteAsync(projectPath, arguments, isRun: false, environment);

    /// <summary><c>dotnet workload restore</c> for the project, from its folder (so its global.json picks the SDK).</summary>
    public Task<int> InstallAndroidWorkloadAsync(string projectPath)
        => ExecuteAsync(projectPath, AndroidDeploy.InstallWorkloadCommandLine(projectPath), isRun: false);

    public void Stop()
    {
        var process = _activeProcess;
        if (process is null)
            return;

        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Debug.WriteLine($"Could not stop dotnet process: {ex}");
        }
    }

    private async Task<int> ExecuteAsync(string projectPath, IReadOnlyList<string> arguments, bool isRun,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = Path.GetDirectoryName(projectPath)!,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);
        if (environment is not null)
            foreach (var (name, value) in environment)
                process.StartInfo.Environment[name] = value;
        var started = DateTime.UtcNow;
        var xamlFailures = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Could not start the dotnet process.");

            _activeProcess = process;
            var standardOutput = ReadOutputAsync(process.StandardOutput, isRun, xamlFailures);
            var standardError = ReadOutputAsync(process.StandardError, isRun, xamlFailures);
            await process.WaitForExitAsync();
            await Task.WhenAll(standardOutput, standardError);
            if (process.ExitCode != 0)
                foreach (var project in xamlFailures)
                    AvaloniaXamlBuildRepair.ForgetUncompiledAssemblies(project, started);
            return process.ExitCode;
        }
        finally
        {
            if (ReferenceEquals(_activeProcess, process))
                _activeProcess = null;
            process.Dispose();
        }
    }

    /// <param name="xamlFailures">Gets the projects whose XAML failed to compile (see <see cref="AvaloniaXamlBuildRepair"/>).</param>
    private async Task ReadOutputAsync(StreamReader reader, bool isRun, HashSet<string> xamlFailures)
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.Contains("AVLN", StringComparison.Ordinal)
                && BuildOutputParser.TryParseLine(line) is { } diagnostic
                && AvaloniaXamlBuildRepair.IsXamlCompileError(diagnostic)
                && AvaloniaXamlBuildRepair.ProjectOf(diagnostic) is { } project)
                lock (xamlFailures)
                    xamlFailures.Add(project);
            OutputReceived?.Invoke(line, isRun);
        }
    }

    public void Dispose() => Stop();
}
