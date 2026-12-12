using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AXamlIDE.RoslynExtension;

namespace AXamlIDE.Services.Lsp;

/// <summary>
/// The Roslyn extension's unused types and members (<see cref="UnusedSymbolsResponse"/>) as Problems entries for a code
/// analysis run, less what XAML uses: Roslyn's solution has no .axaml in it, so a view model property only a binding
/// reads, or a view only an x:Class or a DataTemplate names, looks unused to it. Any name that appears as a word in
/// the workspace's .axaml/.xaml files is taken to be used.
/// </summary>
public static class UnusedSymbolFindings
{
    /// <summary>Our code for these in Problems (Roslyn's own for unused private members is IDE0051).</summary>
    public const string Code = "AX0001";

    /// <summary>By file, the findings whose name isn't in <paramref name="xamlWords"/>, as Info diagnostics drawn faded.</summary>
    public static Dictionary<string, IReadOnlyList<LspDiagnostic>> ToDiagnostics(UnusedSymbolsResponse response, IReadOnlySet<string> xamlWords)
    {
        var files = new Dictionary<string, IReadOnlyList<LspDiagnostic>>(StringComparer.Ordinal);
        foreach (var file in response.Files)
        {
            var diagnostics = file.Symbols.Where(symbol => !IsUsedByXaml(symbol.Name, xamlWords)).Select(ToDiagnostic).ToList();
            if (diagnostics.Count > 0)
                files[file.Path] = diagnostics;
        }
        return files;
    }

    /// <summary>
    /// Whether XAML may use it: the name itself, or an Avalonia property's parts, which XAML reaches by the property's
    /// name: shell:KeyMap.CommandId="..." calls SetCommandId (and GetCommandId), and CommandIdProperty is the field.
    /// </summary>
    public static bool IsUsedByXaml(string name, IReadOnlySet<string> xamlWords)
        => xamlWords.Contains(name)
           || (name.Length > 3 && (name.StartsWith("Get", StringComparison.Ordinal) || name.StartsWith("Set", StringComparison.Ordinal))
               && xamlWords.Contains(name[3..]))
           || (name.Length > 8 && name.EndsWith("Property", StringComparison.Ordinal) && xamlWords.Contains(name[..^8]));

    /// <summary>"Public method 'OrderService.Recalculate' is never used in the solution."</summary>
    public static string MessageFor(UnusedSymbol symbol)
    {
        var name = symbol.ContainingType is { Length: > 0 } type ? $"{type}.{symbol.Name}" : symbol.Name;
        var what = $"{symbol.Accessibility} {symbol.Kind}";
        return $"{char.ToUpperInvariant(what[0])}{what[1..]} '{name}' is never used in the solution.";
    }

    private static LspDiagnostic ToDiagnostic(UnusedSymbol symbol)
    {
        // In the LSP's shape, read as the server's own are, so Problems shows the code and the editor fades it.
        var json = JsonSerializer.Serialize(new
        {
            range = symbol.Range,
            severity = LspDiagnosticSeverity.Information,
            code = Code,
            source = "AXamlIDE",
            message = MessageFor(symbol),
            tags = new[] { 1 }   // Unnecessary
        });
        using var document = JsonDocument.Parse(json);
        return LspClient.ParseDiagnostic(document.RootElement.Clone());
    }

    /// <summary>Every identifier-like word in the .axaml and .xaml files under <paramref name="roots"/> (not bin/obj).</summary>
    public static HashSet<string> XamlWords(IEnumerable<string> roots)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots.Where(Directory.Exists))
            foreach (var path in XamlFiles(root))
            {
                try
                {
                    AddWords(File.ReadAllText(path), words);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // unreadable: its names just aren't counted
                }
            }
        return words;
    }

    /// <summary>The runs of letters, digits and underscores in <paramref name="text"/>.</summary>
    public static void AddWords(string text, HashSet<string> words)
    {
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var isWordChar = i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_');
            if (isWordChar && start < 0)
                start = i;
            else if (!isWordChar && start >= 0)
            {
                words.Add(text[start..i]);
                start = -1;
            }
        }
    }

    private static IEnumerable<string> XamlFiles(string root)
    {
        var pending = new Stack<string>([root]);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(directory).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                var name = Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    if (!(name.StartsWith('.') || name is "bin" or "obj" or "node_modules"))
                        pending.Push(entry);
                }
                else if (name.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                    yield return entry;
            }
        }
    }
}
