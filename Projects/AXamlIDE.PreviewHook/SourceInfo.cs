using System.Reflection;

namespace AXamlIDE.PreviewHook;

/// <summary>
/// Where a control came from in XAML: Avalonia's XamlSourceInfo (11.3 and later; its previewer fills it in from 12.2,
/// for a Debug build of the app). Read by reflection, since the hook compiles against Avalonia 11.0.
/// </summary>
internal readonly record struct SourceInfo(string Uri, int Line, int Column)
{
    private static bool _looked;
    private static MethodInfo? _get;
    private static PropertyInfo? _uri, _line, _column;

    public static SourceInfo? Of(object target)
    {
        if (!_looked)
        {
            _looked = true;
            var type = Type.GetType("Avalonia.Markup.Xaml.Diagnostics.XamlSourceInfo, Avalonia.Markup.Xaml");
            _get = type?.GetMethod("GetXamlSourceInfo", BindingFlags.Public | BindingFlags.Static, [typeof(object)]);
            _uri = type?.GetProperty("SourceUri");
            _line = type?.GetProperty("LineNumber");
            _column = type?.GetProperty("LinePosition");
        }
        if (_get?.Invoke(null, [target]) is not { } info)
            return null;
        return new SourceInfo(_uri?.GetValue(info)?.ToString() ?? "", (int)_line!.GetValue(info)!, (int)_column!.GetValue(info)!);
    }
}
