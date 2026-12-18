using System.Reflection;
using System.Reflection.Metadata;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AXamlIDE.PreviewHook;

/// <summary>
/// C# hot reload inside an app the IDE ran (Run, not Debug): the IDE works out the changes with Roslyn (its extension
/// in the C# language server) and sends them here as .NET's metadata/IL/PDB deltas, which go into the running
/// assemblies with MetadataUpdater.ApplyUpdate, as dotnet watch's agent does. The app was started with
/// DOTNET_MODIFIABLE_ASSEMBLIES=debug, without which the runtime refuses.
///
/// Request: "csharp updates" (base64 JSON: [{module, metadata, il, pdb, types}], the extension's HotReloadModuleUpdate).
/// Answers: "ok count" (assemblies updated, including ones the app hasn't loaded yet: those get it when they load),
/// "skip reason" or "error 0 0 message" (base64), as <see cref="HotReload"/>'s.
/// After an update, the app's [MetadataUpdateHandler]s run (ClearCache, then UpdateApplication), as under dotnet watch:
/// .NET's own clears its reflection caches, so a property added to a view model is seen by bindings.
/// </summary>
internal static class CodeReload
{
    private sealed record Update(
        [property: JsonPropertyName("module")] Guid Module,
        [property: JsonPropertyName("metadata")] string Metadata,
        [property: JsonPropertyName("il")] string IL,
        [property: JsonPropertyName("pdb")] string Pdb,
        [property: JsonPropertyName("types")] int[]? Types);

    // Updates for assemblies the app hadn't loaded yet, applied (in order) when they load.
    private static readonly List<Update> Pending = new();
    private static bool _watchingLoads;

    /// <summary>Runs on the UI thread.</summary>
    public static string Apply(string updates64)
    {
        if (!MetadataUpdater.IsSupported)
            return Skip("the app wasn't started for it (C# changes apply under Run, not Debug): restart it to see them.");

        List<Update> updates;
        try
        {
            updates = JsonSerializer.Deserialize<List<Update>>(Convert.FromBase64String(updates64)) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return Error(ex.Message);
        }

        var changed = new List<Type>();
        try
        {
            foreach (var update in updates)
            {
                if (Loaded(update.Module) is { } assembly)
                    changed.AddRange(ApplyTo(assembly, update));
                else
                    lock (Pending)
                    {
                        Pending.Add(update);
                        WatchLoads();
                    }
            }
        }
        catch (Exception ex)
        {
            return Error(ex is InvalidOperationException or NotSupportedException
                ? ex.Message + " Restart the app to see the change."
                : ex.ToString());
        }
        RunHandlers(changed);
        return "ok " + updates.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static Assembly? Loaded(Guid module)
        => AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => !a.IsDynamic && a.ManifestModule.ModuleVersionId == module);

    private static IEnumerable<Type> ApplyTo(Assembly assembly, Update update)
    {
        MetadataUpdater.ApplyUpdate(assembly,
            Convert.FromBase64String(update.Metadata), Convert.FromBase64String(update.IL), Convert.FromBase64String(update.Pdb));
        var types = new List<Type>();
        foreach (var token in update.Types ?? [])
        {
            try
            {
                types.Add(assembly.ManifestModule.ResolveType(token));
            }
            catch (ArgumentException)
            {
                // A token the module can't resolve (yet): the handlers are told about the others.
            }
        }
        return types;
    }

    private static void WatchLoads()
    {
        if (_watchingLoads)
            return;
        _watchingLoads = true;
        AppDomain.CurrentDomain.AssemblyLoad += (_, e) => StartupHook.Guard(() =>
        {
            List<Update> mine;
            lock (Pending)
            {
                mine = Pending.Where(u => !e.LoadedAssembly.IsDynamic && u.Module == e.LoadedAssembly.ManifestModule.ModuleVersionId).ToList();
                Pending.RemoveAll(mine.Contains);
            }
            foreach (var update in mine)
                ApplyTo(e.LoadedAssembly, update);
        });
    }

    /// <summary>Every [assembly: MetadataUpdateHandler(typeof(X))]: all the ClearCache(Type[]?) first, then UpdateApplication(Type[]?).</summary>
    private static void RunHandlers(List<Type> changed)
    {
        var handlers = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic)
            .SelectMany(a =>
            {
                try
                {
                    return a.GetCustomAttributes<MetadataUpdateHandlerAttribute>().Select(h => h.HandlerType);
                }
                catch (Exception)
                {
                    return [];
                }
            })
            .Distinct()
            .ToList();
        object?[] arguments = [changed.Count == 0 ? null : changed.Distinct().ToArray()];
        foreach (var name in new[] { "ClearCache", "UpdateApplication" })
            foreach (var handler in handlers)
                if (handler.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof(Type[])]) is { } method)
                    StartupHook.Guard(() => method.Invoke(null, arguments));
    }

    private static string Skip(string reason) => "skip " + Convert.ToBase64String(Encoding.UTF8.GetBytes(reason));

    private static string Error(string message) => "error 0 0 " + Convert.ToBase64String(Encoding.UTF8.GetBytes(message));
}
