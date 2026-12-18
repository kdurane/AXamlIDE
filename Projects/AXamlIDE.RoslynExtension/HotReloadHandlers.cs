using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Extensions;

namespace AXamlIDE.RoslynExtension;

/// <summary>
/// C# hot reload for a program the IDE ran (Run, not Debug): Roslyn's own Edit and Continue engine, the one VS and
/// dotnet watch use, on the server's live Solution. It compares the code now with the code the program was built from
/// and emits metadata/IL/PDB deltas, which the IDE passes to the program (the hook applies them with
/// MetadataUpdater.ApplyUpdate). Edits a running program can't take (rude edits: a changed signature, a removed
/// member) come back as problems.
///
/// Roslyn's engine isn't public: it's reached through its UnitTestingHotReloadService (internal, in
/// Microsoft.CodeAnalysis.Features; made for exactly this, a session without a debugger) by reflection. If a server
/// update changes it, starting a session fails with a message and nothing else is affected.
/// </summary>
internal static class HotReloadSession
{
    private const string ServiceType = "Microsoft.CodeAnalysis.ExternalAccess.UnitTesting.Api.UnitTestingHotReloadService";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static object? _service;

    public static async Task<HotReloadStartResponse> StartAsync(Solution solution, IReadOnlyList<string> capabilities, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            End();
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => a.GetName().Name == "Microsoft.CodeAnalysis.Features")
                .Select(a => a.GetType(ServiceType))
                .FirstOrDefault(t => t is not null);
            if (type is null)
                return new HotReloadStartResponse(false, "this C# language server has no hot reload service");
            var service = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null, [solution.Workspace.Services], culture: null)!;
            var start = type.GetMethod("StartSessionAsync")!;
            await (Task)start.Invoke(service, [solution, capabilities.ToImmutableArray(), ct])!;
            _service = service;
            return new HotReloadStartResponse(true, null);
        }
        catch (Exception ex)
        {
            return new HotReloadStartResponse(false, Unwrap(ex).Message);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<HotReloadUpdateResponse> UpdateAsync(Solution solution, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            if (_service is not { } service)
                return new HotReloadUpdateResponse("nosession", [], []);
            var emit = service.GetType().GetMethod("EmitSolutionUpdateAsync")!;
            var task = (Task)emit.Invoke(service, [solution, true, ct])!;
            await task;
            // (ImmutableArray<Update> updates, ImmutableArray<Diagnostic> diagnostics)
            var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
            var updates = (IEnumerable)result.GetType().GetField("Item1")!.GetValue(result)!;
            var diagnostics = (ImmutableArray<Diagnostic>)result.GetType().GetField("Item2")!.GetValue(result)!;

            var problems = diagnostics
                .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
                .Select(Problem)
                .ToList();
            if (problems.Any(p => p.IsError))
                return new HotReloadUpdateResponse("blocked", [], problems);

            var modules = new List<HotReloadModuleUpdate>();
            foreach (var update in updates)
            {
                var updateType = update.GetType();
                T Field<T>(string name) => (T)updateType.GetField(name)!.GetValue(update)!;
                modules.Add(new HotReloadModuleUpdate(
                    Field<Guid>("ModuleId"),
                    Convert.ToBase64String(Field<ImmutableArray<byte>>("MetadataDelta").AsSpan()),
                    Convert.ToBase64String(Field<ImmutableArray<byte>>("ILDelta").AsSpan()),
                    Convert.ToBase64String(Field<ImmutableArray<byte>>("PdbDelta").AsSpan()),
                    Field<ImmutableArray<int>>("UpdatedTypes")));
            }
            return new HotReloadUpdateResponse(modules.Count == 0 ? "none" : "ready", modules, problems);
        }
        catch (Exception ex)
        {
            return new HotReloadUpdateResponse("failed", [], [], Unwrap(ex).Message);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<HotReloadEndResponse> EndAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            return new HotReloadEndResponse(End());
        }
        finally
        {
            Gate.Release();
        }
    }

    private static bool End()
    {
        if (_service is not { } service)
            return false;
        _service = null;
        try
        {
            service.GetType().GetMethod("EndSession")!.Invoke(service, []);
        }
        catch (Exception)
        {
            // Already gone: nothing to end.
        }
        return true;
    }

    private static HotReloadProblem Problem(Diagnostic diagnostic)
    {
        var span = diagnostic.Location.GetMappedLineSpan();
        var placed = diagnostic.Location.IsInSource && span.IsValid;
        return new HotReloadProblem(
            diagnostic.Id,
            diagnostic.GetMessage(),
            placed ? span.Path : null,
            placed ? span.StartLinePosition.Line + 1 : 0,
            placed ? span.StartLinePosition.Character + 1 : 0,
            diagnostic.Severity == DiagnosticSeverity.Error);
    }

    private static Exception Unwrap(Exception ex)
    {
        while (ex is TargetInvocationException { InnerException: { } inner })
            ex = inner;
        return ex;
    }
}

public sealed class HotReloadStartHandler : IExtensionWorkspaceMessageHandler<HotReloadStartRequest, HotReloadStartResponse>
{
    public Task<HotReloadStartResponse> ExecuteAsync(HotReloadStartRequest message, ExtensionWorkspaceMessageContext context,
        CancellationToken cancellationToken)
        => HotReloadSession.StartAsync(context.Solution, message.Capabilities ?? [], cancellationToken);
}

public sealed class HotReloadUpdateHandler : IExtensionWorkspaceMessageHandler<HotReloadUpdateRequest, HotReloadUpdateResponse>
{
    public Task<HotReloadUpdateResponse> ExecuteAsync(HotReloadUpdateRequest message, ExtensionWorkspaceMessageContext context,
        CancellationToken cancellationToken)
        => HotReloadSession.UpdateAsync(context.Solution, cancellationToken);
}

public sealed class HotReloadEndHandler : IExtensionWorkspaceMessageHandler<HotReloadEndRequest, HotReloadEndResponse>
{
    public Task<HotReloadEndResponse> ExecuteAsync(HotReloadEndRequest message, ExtensionWorkspaceMessageContext context,
        CancellationToken cancellationToken)
        => HotReloadSession.EndAsync(cancellationToken);
}
