using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AXamlIDE.Services.Debugging;

/// <param name="Debugger">The paused session, for reading values (valid until the debuggee runs again).</param>
/// <param name="Attributes">The session's [DebuggerDisplay] / [DebuggerBrowsable] index.</param>
/// <param name="ResolveFrame">Gives a frame without source its decompiled source (Call Stack, when one is clicked);
/// null when the debugger can't (Just My Code on, or netcoredbg).</param>
public sealed record StopSnapshot(
    string Reason,
    int ThreadId,
    IReadOnlyList<DebugFrame> Frames,
    IReadOnlyDictionary<string, string> Values,
    DebugExceptionInfo? Exception,
    IDebugEvaluator Debugger,
    DebuggerAttributeIndex Attributes,
    Func<DebugFrame, CancellationToken, Task<DebugFrame?>>? ResolveFrame = null)
{
    /// <summary>First frame that has source (Just My Code hides the framework's frames; without it, a decompiled frame has source too).</summary>
    public DebugFrame? Top => Frames.FirstOrDefault(f => f.Path is not null);

    /// <summary>
    /// The stop has code to show: <see cref="Top"/>'s file is on disk. Not when every frame is external (an exception
    /// thrown in framework code from a binding or a dispatcher callback, or Pause while the app idles), nor when the
    /// PDB's path is the build machine's (/_/src/...): the IDE then shows its Break Mode tab instead.
    /// </summary>
    public bool HasSourceToShow => Top is { Path: { } path } && System.IO.File.Exists(path);

    /// <summary>The exception stopped on, as text (type: message, stack, inner exceptions); null for another stop.</summary>
    public string? ExceptionText => Exception?.ToText();
}

/// <summary>
/// Listens to DebugSession events. On "stopped" it gathers the stack, locals and `this` members and raises
/// <see cref="Stopped"/> (on the thread pool - marshal to UI yourself). The Console pane only hears about exceptions
/// (as VS's Output says "Exception thrown"): the stack is the Call Stack window's job.
/// </summary>
public sealed class DebugInspector
{
    private readonly DebugSession _session;
    private readonly DebuggerAttributeIndex _attributes;

    public int ThreadId { get; private set; }
    public StopSnapshot? Current { get; private set; }

    public event Action<StopSnapshot>? Stopped;
    public event Action? Resumed;
    public event Action<string>? Output;

    public DebugInspector(DebugSession session)
    {
        _session = session;
        _attributes = new DebuggerAttributeIndex(() => session.LoadedModules);
        session.EventReceived += OnEvent;
    }

    public void Detach() => _session.EventReceived -= OnEvent;

    private void OnEvent(JsonElement e)
    {
        switch (e.GetProperty("event").GetString())
        {
            case "stopped" when e.TryGetProperty("body", out var body):
                // Fire and forget: awaiting DAP requests here would block the message pump.
                _ = HandleStoppedAsync(body);
                break;
            case "continued":
                Current = null;
                Resumed?.Invoke();
                break;
        }
    }

    private async Task HandleStoppedAsync(JsonElement body)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var ct = cts.Token;

            var reason = body.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";
            var threadId = body.TryGetProperty("threadId", out var t) ? t.GetInt32() : 0;
            ThreadId = threadId;

            var frames = await _session.GetStackAsync(threadId, ct: ct);
            var values = new Dictionary<string, string>();
            var top = frames.FirstOrDefault(f => f.Path is not null);
            if (top is not null)
            {
                // The stop still shows (the line, stepping) when the values can't be read: SharpDbg 0.1.19 fails
                // 'variables' in async methods ("Object is in a zombie state").
                try
                {
                    await CollectValuesAsync(top.Id, values, ct);
                }
                catch (Exception ex)
                {
                    Output?.Invoke($"[debug] Could not read the values here: {ex.Message}");
                }
            }

            var exception = reason == "exception" ? await _session.GetExceptionInfoAsync(threadId, ct) : null;

            var snapshot = new StopSnapshot(reason, threadId, frames, values, exception, _session, _attributes,
                _session.CanResolveFrames ? _session.ResolveFrameAsync : null);
            Current = snapshot;
            if (exception is not null)
                Output?.Invoke($"[debug] {exception.Title}: {exception.Exception.TypeName}: {exception.Exception.Message}");
            Stopped?.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            Output?.Invoke($"[debug] Could not inspect stop: {ex.Message}");
        }
    }

    private async Task CollectValuesAsync(int frameId, Dictionary<string, string> values, CancellationToken ct)
    {
        var locals = await _session.GetLocalsAsync(frameId, ct);
        foreach (var v in locals)
            if (v.Name != "this" && v.VariablesReference == 0)
                values.TryAdd(v.Name, Shorten(v.Value)); // locals win over members of the same name

        // One level of `this`: primitives/strings only, so we never expand big object graphs
        // (note: property expansion runs getters inside the debuggee).
        var self = locals.FirstOrDefault(v => v.Name == "this");
        if (self is { VariablesReference: > 0 })
            foreach (var m in await _session.GetVariablesAsync(self.VariablesReference, ct))
                if (m.VariablesReference == 0)
                    values.TryAdd(m.Name, Shorten(m.Value));
    }

    private static string Shorten(string value) =>
        value.Length <= 40 ? value : value[..39] + "…";
}
