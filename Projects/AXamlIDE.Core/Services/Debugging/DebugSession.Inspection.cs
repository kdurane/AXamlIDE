using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AXamlIDE.Services.Debugging;

/// <summary>A stack frame. Column, EndLine and EndColumn (from 1, end exclusive; 0 when the debugger didn't say) mark the
/// part of the line that's running: the statement, or the lambda body inside it.</summary>
public sealed record DebugFrame(int Id, string Name, string? Path, int Line, int Column = 0, int EndLine = 0, int EndColumn = 0);

public sealed partial class DebugSession : IDebugEvaluator
{
    public bool FormatsValues => Adapter.FormatsValues;

    public Task StepOverAsync(int threadId, CancellationToken ct = default) => SendAsync("next", new { threadId }, ct);
    public Task StepIntoAsync(int threadId, CancellationToken ct = default) => SendAsync("stepIn", new { threadId }, ct);
    public Task StepOutAsync(int threadId, CancellationToken ct = default) => SendAsync("stepOut", new { threadId }, ct);
    public Task PauseAsync(int threadId, CancellationToken ct = default)
    {
        _passAttachPause = false;   // a pause asked for is shown
        return SendAsync("pause", new { threadId }, ct);
    }

    /// <summary>Ids of the debuggee's threads (DAP "threads"), in the adapter's order; the first is usually the main thread.</summary>
    public async Task<IReadOnlyList<int>> GetThreadIdsAsync(CancellationToken ct = default)
    {
        using var r = await RequestAsync("threads", new { }, ct);
        var ids = new List<int>();
        if (r.RootElement.TryGetProperty("body", out var body) && body.TryGetProperty("threads", out var threads))
            foreach (var thread in threads.EnumerateArray())
                ids.Add(thread.GetProperty("id").GetInt32());
        return ids;
    }

    private async Task SendAsync(string command, object args, CancellationToken ct)
    {
        using var _ = await RequestAsync(command, args, ct);
    }

    public async Task<IReadOnlyList<DebugFrame>> GetStackAsync(int threadId, int levels = 50, CancellationToken ct = default)
    {
        using var r = await RequestAsync("stackTrace", new { threadId, startFrame = 0, levels }, ct);
        return [.. r.RootElement.GetProperty("body").GetProperty("stackFrames").EnumerateArray().Select(ReadFrame)];
    }

    /// <summary>
    /// The debugger can decompile a frame that has no source (SharpDbg, with Just My Code off): Call Stack then lists
    /// each external frame, and clicking one shows its decompiled code (<see cref="ResolveFrameAsync"/>).
    /// </summary>
    public bool CanResolveFrames => Adapter.DecompilesExternalCode && !JustMyCode;

    /// <summary>
    /// A frame without source, again with its source: SharpDbg decompiles the frame's assembly (its own
    /// resolveStackFrame request). Null when it still has none (native code, or the debugger can't).
    /// </summary>
    public async Task<DebugFrame?> ResolveFrameAsync(DebugFrame frame, CancellationToken ct = default)
    {
        if (!CanResolveFrames)
            return null;
        using var r = await RequestAsync("resolveStackFrame", new { stackFrameId = frame.Id }, ct);
        var resolved = ReadFrame(r.RootElement.GetProperty("body").GetProperty("stackFrame"));
        return resolved.Path is null ? null : resolved;
    }

    /// <summary>
    /// A DAP stack frame. A decompiled frame's made-up path becomes the real file its source is written to, and so
    /// does a generated file's (under obj/, not on disk) when its source is in the program's PDB: see ProgramSymbols.
    /// </summary>
    private DebugFrame ReadFrame(JsonElement f)
    {
        var path = f.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.Object && s.TryGetProperty("path", out var p)
            ? p.GetString()
            : null;
        if (DecompiledSources.IsDecompiledPath(path))
            path = DecompiledSources.ToLocalFile(path!);
        else if (path is { Length: > 0 } && Path.IsPathRooted(path) && !File.Exists(path) && _symbols?.GeneratedSourceFile(path) is { } generated)
            path = generated;
        return new DebugFrame(
            f.GetProperty("id").GetInt32(),
            f.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?",
            path,
            f.TryGetProperty("line", out var l) ? l.GetInt32() : 0,
            Int(f, "column"), Int(f, "endLine"), Int(f, "endColumn"));

        static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    }

    /// <summary>Variables of every non-expensive scope of a frame (netcoredbg gives one "Locals" scope, including `this`).</summary>
    public async Task<IReadOnlyList<DebugVariable>> GetLocalsAsync(int frameId, CancellationToken ct = default)
    {
        using var r = await RequestAsync("scopes", new { frameId }, ct);
        var refs = new List<int>();
        foreach (var scope in r.RootElement.GetProperty("body").GetProperty("scopes").EnumerateArray())
        {
            if (scope.TryGetProperty("expensive", out var exp) && exp.ValueKind == JsonValueKind.True)
                continue;
            refs.Add(scope.GetProperty("variablesReference").GetInt32());
        }

        var all = new List<DebugVariable>();
        foreach (var reference in refs)
            all.AddRange(await GetVariablesAsync(reference, ct));
        return all;
    }

    public async Task<IReadOnlyList<DebugVariable>> GetVariablesAsync(int variablesReference, CancellationToken ct = default)
    {
        using var r = await RequestAsync("variables", new { variablesReference }, ct);
        var list = new List<DebugVariable>();
        foreach (var v in r.RootElement.GetProperty("body").GetProperty("variables").EnumerateArray())
            list.Add(ToVariable(v) with { Container = variablesReference });
        return list;
    }

    public async Task<DebugEvaluation> EvaluateAsync(int frameId, string expression, string context = "hover",
        CancellationToken ct = default)
    {
        try
        {
            using var r = await RequestAsync("evaluate", new { expression, frameId, context }, ct);
            var body = r.RootElement.GetProperty("body");
            return new DebugEvaluation(new DebugVariable(
                expression,
                body.TryGetProperty("result", out var res) ? res.GetString() ?? "" : "",
                body.TryGetProperty("type", out var t) ? t.GetString() : null,
                body.TryGetProperty("variablesReference", out var vr) ? vr.GetInt32() : 0,
                expression), null);
        }
        catch (DebugAdapterException ex)
        {
            return new DebugEvaluation(null, ex.AdapterMessage);
        }
    }

    public async Task<DebugEvaluation> SetExpressionAsync(int frameId, string expression, string value, CancellationToken ct = default)
    {
        try
        {
            using var r = await RequestAsync("setExpression", new { expression, value, frameId }, ct);
            var body = r.RootElement.GetProperty("body");
            return new DebugEvaluation(new DebugVariable(
                expression,
                body.TryGetProperty("value", out var v) ? v.GetString() ?? "" : value,
                body.TryGetProperty("type", out var t) ? t.GetString() : null,
                body.TryGetProperty("variablesReference", out var vr) ? vr.GetInt32() : 0,
                expression), null);
        }
        catch (DebugAdapterException ex) when (ex.AdapterMessage.Contains("not supported", StringComparison.OrdinalIgnoreCase))
        {
            // SharpDbg has no setExpression, but evaluates an assignment (as an Immediate window does).
            var assigned = await EvaluateAsync(frameId, $"{expression} = {value}", "repl", ct);
            return assigned.Value is { } result ? new DebugEvaluation(result with { Name = expression }, null) : assigned;
        }
        catch (DebugAdapterException ex)
        {
            return new DebugEvaluation(null, ex.AdapterMessage);
        }
    }

    public bool SetsExpressions => Capabilities.SetExpression;

    public bool SetsVariables => Capabilities.SetVariable;

    public async Task<DebugEvaluation> SetVariableAsync(int container, string name, string value, CancellationToken ct = default)
    {
        try
        {
            using var r = await RequestAsync("setVariable", new { variablesReference = container, name, value }, ct);
            var body = r.RootElement.GetProperty("body");
            return new DebugEvaluation(new DebugVariable(
                name,
                body.TryGetProperty("value", out var v) ? v.GetString() ?? "" : value,
                body.TryGetProperty("type", out var t) ? t.GetString() : null,
                body.TryGetProperty("variablesReference", out var vr) ? vr.GetInt32() : 0), null);
        }
        catch (DebugAdapterException ex)
        {
            return new DebugEvaluation(null, ex.AdapterMessage);
        }
    }

    /// <summary>
    /// Set Next Statement: the thread's next statement becomes the one at <paramref name="line"/>
    /// (and <paramref name="column"/>, the statement rather than a lambda in it), in the method it's in, without
    /// running anything in between. DAP's gotoTargets then goto; the adapter then reports a stop there ("goto").
    /// Returns null, or why it couldn't (another method, a line with no code...).
    /// </summary>
    public async Task<string?> GoToLineAsync(int threadId, string path, int line, CancellationToken ct = default)
    {
        if (!Capabilities.GotoTargets)
            return $"{Adapter.Name} can't move the next statement.";
        try
        {
            var column = Adapter.PicksLambdaOnLine ? _symbols?.StatementColumn(path, line) : null;
            using var targets = await RequestAsync("gotoTargets", column is { } c
                ? new { source = new { name = Path.GetFileName(path), path }, line, column = c }
                : (object)new { source = new { name = Path.GetFileName(path), path }, line }, ct);
            if (!targets.RootElement.TryGetProperty("body", out var body) || !body.TryGetProperty("targets", out var list)
                || list.GetArrayLength() == 0)
                return "There's no code on that line to go to.";
            var targetId = list[0].GetProperty("id").GetInt32();
            using var _ = await RequestAsync("goto", new { threadId, targetId }, ct);
            return null;
        }
        catch (DebugAdapterException ex)
        {
            return ex.AdapterMessage is { Length: > 0 } message ? message : "The next statement can't be moved there.";
        }
    }

    /// <summary>The exception the thread stopped on (DAP's exceptionInfo), or null when the debugger can't say.</summary>
    public async Task<DebugExceptionInfo?> GetExceptionInfoAsync(int threadId, CancellationToken ct = default)
    {
        try
        {
            using var r = await RequestAsync("exceptionInfo", new { threadId }, ct);
            return r.RootElement.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Object
                ? DebugExceptionInfo.Parse(body)
                : null;
        }
        catch (DebugAdapterException)
        {
            return null;
        }
    }

    private static DebugVariable ToVariable(JsonElement v) => new(
        v.GetProperty("name").GetString() ?? "?",
        v.TryGetProperty("value", out var val) ? val.GetString() ?? "" : "",
        v.TryGetProperty("type", out var t) ? t.GetString() : null,
        v.TryGetProperty("variablesReference", out var vr) ? vr.GetInt32() : 0,
        v.TryGetProperty("evaluateName", out var e) ? e.GetString() : null);
}
