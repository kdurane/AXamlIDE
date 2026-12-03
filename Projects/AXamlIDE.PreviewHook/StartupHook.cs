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
            // An Avalonia without the API we use: the preview still works, it just forgets its state.
            Console.Error.WriteLine("AXamlIDE preview hook: " + ex.Message);
        }
    }

    // Kept out of Initialize so a missing Avalonia member fails here, inside the try, not when Initialize is compiled.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Register() => PreviewState.Register();
}
