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
            // An Avalonia without the API we use: the preview still works, it just has none of this.
            Console.Error.WriteLine("AXamlIDE preview hook: " + ex.Message);
        }
    }

    // Kept out of Initialize so a missing Avalonia member fails here, inside the try, not when Initialize is compiled.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Register()
    {
        PreviewState.Register();
        PreviewElements.Register();
        PreviewChannel.Start();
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
