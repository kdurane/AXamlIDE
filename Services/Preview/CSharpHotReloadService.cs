using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.RoslynExtension;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Running;
using AXamlIDE.Services.Settings;
using AXamlIDE.Shell;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.Services.Preview;

/// <summary>
/// C# hot reload for a program started with Run (VS's Hot Reload without the debugger): saving a .cs file works out
/// what changed with Roslyn's Edit and Continue engine (our extension in the C# language server, HotReloadHandlers.cs)
/// and sends the deltas to the hook in the program, which applies them (CodeReload.cs). Changed method bodies and
/// added members take effect; edits a running program can't take say "restart" in the status bar.
///
/// Nothing runs unless a program is running from Run with it on: a session starts as Run launches (the code then is
/// what was built) and ends with it, and only saving a .cs file asks for an update. Not under the debugger: there .NET
/// only takes changes through the debugger, which ours can't do yet.
/// </summary>
public sealed class CSharpHotReloadService
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly LspManager _servers;
    private readonly LiveTreeService _live;
    private readonly IEditorSettings _settings;
    private readonly IMessenger _messenger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Task<RoslynExtensionClient?>? _session;   // the extension the session is in, once started (null: it couldn't)
    private bool _again;

    public CSharpHotReloadService(DocumentManager documents, LspManager servers, LiveTreeService live, IEditorSettings settings, IMessenger messenger)
    {
        _servers = servers;
        _live = live;
        _settings = settings;
        _messenger = messenger;
        documents.Saved += document =>
        {
            if (IsCSharp(document) && _session is not null)
                ApplyAsync().Forget();
        };
    }

    /// <summary>A Run session has C# hot reload (it was started for it).</summary>
    public bool IsActive => _session is not null;

    public static bool IsCSharp(OpenDocument? document)
        => document is not null && Path.GetExtension(document.Path).Equals(".cs", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a program about to be run in <paramref name="configuration"/> should be started for C# hot reload
    /// (Run, not Debug; only a Debug build's assemblies can be changed).
    /// </summary>
    public bool WantsFor(string configuration)
        => _settings.Features.CSharpHotReload && string.Equals(configuration, "Debug", StringComparison.OrdinalIgnoreCase);

    /// <summary>Run is starting a program built from the code as it is now: start a session (in the background).</summary>
    public void Start() => _session = StartAsync();

    private async Task<RoslynExtensionClient?> StartAsync()
    {
        try
        {
            if (await _servers.GetClientAsync(LanguageIds.CSharp) is not { } client
                || await RoslynExtensionClient.ForAsync(client) is not ({ SupportsHotReload: true } extension, _))
                return null;
            var started = await extension.HotReloadStartAsync(CSharpHotReloadProtocol.Capabilities, CancellationToken.None);
            if (!started.Started)
            {
                _messenger.Send(new StatusMessage($"C# Hot Reload couldn't start: {started.Error}"));
                return null;
            }
            return extension;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The program ended.</summary>
    public void End()
    {
        if (_session is not { } session)
            return;
        _session = null;
        EndAsync(session).Forget();
    }

    private static async Task EndAsync(Task<RoslynExtensionClient?> session)
    {
        try
        {
            if (await session is { } extension)
                await extension.HotReloadEndAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or OperationCanceledException)
        {
            // The server went: the session went with it.
        }
    }

    /// <summary>
    /// Sends the code's changes to the running program (saving does it; so does Hot Reload, Alt+F10, on a .cs file,
    /// unsaved edits included). Saves close together (Save All) make one update, then one more if needed.
    /// </summary>
    public async Task ApplyAsync()
    {
        if (_session is not { } session)
        {
            Status("C# Hot Reload works for programs started with Run (Start Without Debugging) in Debug: restart the app to see C# changes.");
            return;
        }
        // Asked for before trying the gate: an update going on sees it and does one more round.
        _again = true;
        if (!await _gate.WaitAsync(0))
            return;
        try
        {
            while (_again)
            {
                _again = false;
                if (await session is not { } extension)
                {
                    Status("C# Hot Reload isn't on for this run (the C# language server couldn't start it): restart the app to see C# changes.");
                    return;
                }
                Status("C# Hot Reload: applying…");
                var update = await extension.HotReloadUpdateAsync(CancellationToken.None).WaitAsync(Timeout);
                string? answer = null;
                if (update.Status == "ready")
                    answer = await _live.RequestAsync(CSharpHotReloadProtocol.Request(update.Updates), Timeout);
                Status(CSharpHotReloadProtocol.Describe(update, answer));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
        {
            Status($"C# Hot Reload failed: {ex.Message}. Restart the app to see the change.");
        }
        finally
        {
            _gate.Release();
        }
        if (_again)
            ApplyAsync().Forget();
    }

    private void Status(string text) => _messenger.Send(new StatusMessage(text));
}
