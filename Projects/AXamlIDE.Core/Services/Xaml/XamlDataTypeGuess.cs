using System;
using System.Collections.Generic;
using System.Linq;

namespace AXamlIDE.Services.Xaml;

/// <summary>
/// Which view model a view most likely binds to, from its x:Class and the naming conventions Avalonia's templates and
/// CommunityToolkit.Mvvm projects use: MainWindow → MainWindowViewModel, SettingsView → SettingsViewModel. Then how to
/// write that type in the file: with an xmlns it already declares for the namespace, or a new one.
/// </summary>
public static class XamlDataTypeGuess
{
    private static readonly string[] ViewSuffixes = ["View", "Window", "Page", "Dialog", "Control", "UserControl"];

    /// <summary>Short type names to look for, most likely first.</summary>
    public static IReadOnlyList<string> Candidates(string className)
    {
        var name = className[(className.LastIndexOf('.') + 1)..];
        var candidates = new List<string> { name + "ViewModel", name + "Model" };
        foreach (var suffix in ViewSuffixes)
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal))
                candidates.Add(name[..^suffix.Length] + "ViewModel");
        return [.. candidates.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The best of the types found: the most likely name, then the one whose namespace shares most with the view's
    /// (App.Views.MainView picks App.ViewModels.MainViewModel over Other.MainViewModel). Null if none is in the
    /// view's root namespace.
    /// </summary>
    public static string? Pick(string className, IReadOnlyList<string> candidates, IEnumerable<string> foundFullNames)
    {
        var root = className.Split('.')[0];
        return foundFullNames
            .Where(full => full.Split('.')[0] == root)
            .OrderBy(full => IndexOf(candidates, full[(full.LastIndexOf('.') + 1)..]))
            .ThenByDescending(full => SharedPrefix(full, className))
            .FirstOrDefault();
    }

    /// <summary>
    /// The quick fix that adds x:DataType for <paramref name="fullName"/> to <paramref name="root"/>: with its existing
    /// prefix for the namespace (xmlns:vm="using:App.ViewModels" or clr-namespace), else declaring "vm" (or vm2...).
    /// </summary>
    public static XamlQuickFix Fix(string text, XamlElement root, string fullName)
    {
        var dot = fullName.LastIndexOf('.');
        var ns = dot < 0 ? "" : fullName[..dot];
        var name = fullName[(dot + 1)..];

        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in root.Attributes)
        {
            if (!attribute.Name.StartsWith("xmlns:", StringComparison.Ordinal) || attribute.Value is not { } uri)
                continue;
            var prefix = attribute.Name["xmlns:".Length..];
            declared.Add(prefix);
            if (NamespaceOf(uri) == ns)
                return XamlLint.AddDataTypeFix(text, root, $"{prefix}:{name}", xmlns: null);
        }

        var newPrefix = "vm";
        for (var n = 2; declared.Contains(newPrefix); n++)
            newPrefix = "vm" + n;
        return XamlLint.AddDataTypeFix(text, root, $"{newPrefix}:{name}", (newPrefix, "using:" + ns));
    }

    /// <summary>"using:A.B" or "clr-namespace:A.B;assembly=X" as "A.B"; null for URL namespaces.</summary>
    private static string? NamespaceOf(string uri)
    {
        if (uri.StartsWith("using:", StringComparison.Ordinal))
            return uri["using:".Length..].Trim();
        if (uri.StartsWith("clr-namespace:", StringComparison.Ordinal))
        {
            var rest = uri["clr-namespace:".Length..];
            var semicolon = rest.IndexOf(';');
            return (semicolon < 0 ? rest : rest[..semicolon]).Trim();
        }
        return null;
    }

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
            if (list[i] == value)
                return i;
        return int.MaxValue;
    }

    private static int SharedPrefix(string a, string b)
    {
        var n = 0;
        while (n < a.Length && n < b.Length && a[n] == b[n])
            n++;
        return n;
    }
}
