using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AXamlIDE.Services.Settings;

namespace AXamlIDE.Services.Preview;

/// <summary>
/// The IDE's end of the hook in programs it runs, for the Live Visual Tree and XAML hot reload
/// (<see cref="XamlHotReloadService"/>): when an Avalonia program is run or debugged from the IDE, it's started with
/// our hook (Projects/AXamlIDE.PreviewHook, in its live mode: LiveTree) in DOTNET_STARTUP_HOOKS and a channel to talk
/// to it (<see cref="PreviewHookChannel"/>, port and token in AXAMLIDE_LIVE_CHANNEL). For hot reload it also gets the
/// path of Avalonia's designer host (AXAMLIDE_XAML_LOADER), whose XAML compiler the hook borrows. Nothing is added when
/// both Features.LiveVisualTree and Features.XamlHotReload are off, or the program isn't an Avalonia app (no
/// Avalonia.Base.dll beside it).
/// </summary>
public sealed class LiveTreeService(IEditorSettings settings)
{
    public const string ChannelVariable = "AXAMLIDE_LIVE_CHANNEL";
    public const string XamlLoaderVariable = "AXAMLIDE_XAML_LOADER";

    private PreviewHookChannel? _channel;

    /// <summary>A program with the hook started or ended (the panel connects or empties).</summary>
    public event Action? SessionChanged;

    /// <summary>A program started with the hook is running (its window may not be up yet).</summary>
    public bool IsRunning => _channel is not null;

    /// <summary>The running program's project, for finding the files its controls came from.</summary>
    public string? ProjectPath { get; private set; }

    /// <summary>
    /// The environment variables to start <paramref name="programPath"/> with, so the hook loads: empty when it
    /// shouldn't. Starts a new session (ending any earlier one).
    /// </summary>
    /// <param name="codeChanges">Start it so its running code can be changed (C# hot reload, Run only).</param>
    public IReadOnlyDictionary<string, string?> Prepare(string projectPath, string programPath, bool codeChanges = false)
    {
        End();
        var hook = Path.Combine(AppContext.BaseDirectory, "previewhook", "AXamlIDE.PreviewHook.dll");
        var folder = Path.GetDirectoryName(programPath);
        if (!(settings.Features.LiveVisualTree || settings.Features.XamlHotReload || codeChanges) || folder is null || !File.Exists(hook)
            || !File.Exists(Path.Combine(folder, "Avalonia.Base.dll")))
            return new Dictionary<string, string?>();

        _channel = new PreviewHookChannel();
        ProjectPath = projectPath;
        var existing = Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS");
        SessionChanged?.Invoke();
        var environment = new Dictionary<string, string?>
        {
            ["DOTNET_STARTUP_HOOKS"] = string.IsNullOrEmpty(existing) ? hook : existing + Path.PathSeparator + hook,
            [ChannelVariable] = _channel.EnvironmentValue
        };
        if (settings.Features.XamlHotReload
            && XamlPreviewTargetResolver.FindDesignerHostFor(projectPath, programPath) is { } loader)
            environment[XamlLoaderVariable] = loader;
        if (codeChanges)
            environment[Running.CSharpHotReloadProtocol.ModifiableAssembliesVariable] = "debug";
        return environment;
    }

    /// <summary>The program ended.</summary>
    public void End()
    {
        if (_channel is null)
            return;
        _channel.Dispose();
        _channel = null;
        ProjectPath = null;
        SessionChanged?.Invoke();
    }

    /// <summary>The hook's answer, or null when nothing is running or it doesn't answer (not connected yet).</summary>
    public Task<string?> RequestAsync(string request, TimeSpan? timeout = null)
        => _channel?.RequestAsync(request, timeout) ?? Task.FromResult<string?>(null);
}
