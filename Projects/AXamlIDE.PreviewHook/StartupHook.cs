using System.Runtime.CompilerServices;
using AXamlIDE.PreviewHook;

/// <summary>The runtime's entry point for DOTNET_STARTUP_HOOKS: a type with this name, outside any namespace.</summary>
internal static class StartupHook
{
    public static void Initialize()
    {
        try
        {
            Register();
        }
        catch (Exception ex)
        {
            // An Avalonia without the API we use (or, in an app, no Avalonia at all): it still works, without this.
            // Quiet in an app: its console is the user's.
            if (Environment.GetEnvironmentVariable(LiveTree.ChannelVariable) is null)
                Console.Error.WriteLine("AXamlIDE preview hook: " + ex.Message);
        }
    }

    // Kept out of Initialize so a missing Avalonia member fails here, inside the try, not when Initialize is compiled.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Register()
    {
        ForgetSelf();
        if (Environment.GetEnvironmentVariable(LiveTree.ChannelVariable) is not null)
        {
            // In an app the IDE ran: the Live Visual Tree, and XAML hot reload when the IDE asks for it (nothing that
            // changes how the app behaves until then).
            LiveTree.Register();
            HotReload.Register();
            PreviewChannel.Start(LiveTree.ChannelVariable, () => LiveTree.Dispatcher, LiveTree.Answer);
            return;
        }
        PreviewState.Register();
        PreviewElements.Register();
        PreviewChannel.Start("AXAMLIDE_PREVIEW_CHANNEL", () => PreviewElements.Dispatcher, PreviewElements.Answer);
    }

    /// <summary>Takes this hook out of DOTNET_STARTUP_HOOKS, so programs the app starts don't load it too.</summary>
    private static void ForgetSelf()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS") is not { } hooks)
            return;
        var self = typeof(StartupHook).Assembly.Location;
        var rest = hooks.Split(Path.PathSeparator).Where(hook => hook.Length > 0 && !string.Equals(hook, self, StringComparison.Ordinal));
        Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS", string.Join(Path.PathSeparator, rest) is { Length: > 0 } left ? left : null);
    }

    /// <summary>Runs one of our handlers inside Avalonia's events: a bug in the hook must never break the preview.</summary>
    public static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("AXamlIDE preview hook: " + ex);
        }
    }
}
