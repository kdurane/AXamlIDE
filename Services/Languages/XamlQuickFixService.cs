using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Models;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Settings;
using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Services.Languages;

/// <summary>
/// Quick fixes (Ctrl+., the lightbulb) for the AXAML checks (<see cref="XamlLint"/>), standing in for a language
/// server's code actions. Worked out on the current text when asked, so they always fit it:
///   - AX1001: add x:DataType from the designer's data context, else the view model the x:Class suggests (built);
///   - AX1002: use a resource of the project with the same colour ({DynamicResource Key});
///   - AX1003: name the button after its tooltip.
/// </summary>
public sealed class XamlQuickFixService(XamlLanguageService xaml, XamlResourceService resources, IEditorSettings settings)
{
    /// <summary>At most this many resources are offered for one colour.</summary>
    private const int MaxResourceFixes = 6;

    /// <summary>One of our AXAML check codes (AX1001...), so the lightbulb knows there's something to offer.</summary>
    public static bool IsLintDiagnostic(DiagnosticSegment segment)
        => LspHelpers.DiagnosticCode(segment.RawDiagnostic) is { } code && code.StartsWith("AX1", StringComparison.Ordinal);

    /// <summary>The fixes for the checks' findings between the two offsets, and the findings' messages.</summary>
    public async Task<(IReadOnlyList<XamlQuickFix> Fixes, IReadOnlyList<string> Messages)> GetAsync(
        OpenDocument document, int start, int end)
    {
        var text = document.Document.Text;
        var findings = XamlLint.Find(text, settings.Features.XamlLintRules())
            .Where(f => f.Start <= end && f.End >= start)
            .ToList();
        var fixes = new List<XamlQuickFix>();
        XamlResourceSnapshot? snapshot = null;
        foreach (var finding in findings)
        {
            fixes.AddRange(finding.Fixes);
            if (finding is { Code: XamlLint.MissingDataTypeCode, Fixes.Count: 0, DataTypeTarget: { } target }
                && await xaml.GuessDataTypeFixAsync(document.Path, text, target) is { } guessed)
                fixes.Add(guessed);
            if (finding is { Code: XamlLint.HardcodedColorCode, Color: { } color })
            {
                snapshot ??= await resources.GetAsync(document.Path);
                fixes.AddRange(ColorFixes(text, finding, color, snapshot));
            }
        }
        return ([.. fixes.DistinctBy(f => f.Title, StringComparer.Ordinal)],
            [.. findings.Select(f => f.Message).Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Resources with the finding's colour: brushes for a brush property (Background), colours for a Color one
    /// (GradientStop.Color). Ones that change with the theme first: following the theme is the point.
    /// </summary>
    private static IEnumerable<XamlQuickFix> ColorFixes(string text, XamlLintFinding finding, Services.ColorValues.ArgbColor color, XamlResourceSnapshot snapshot)
    {
        var wantsColor = PropertyNameBefore(text, finding.Start).EndsWith("Color", StringComparison.Ordinal);
        return snapshot.Resources
            .Where(r => r.Color == color && (wantsColor ? r.IsColor : r.IsBrush))
            .GroupBy(r => r.Key, StringComparer.Ordinal)
            .OrderByDescending(g => g.Any(r => r.Theme is not null))
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Take(MaxResourceFixes)
            .Select(g => new XamlQuickFix($"Use {{DynamicResource {g.Key}}}",
                [new XamlTextEdit(finding.Start, finding.End, $"{{DynamicResource {g.Key}}}")]));
    }

    /// <summary>The attribute name whose value starts just before <paramref name="valueOffset"/>.</summary>
    private static string PropertyNameBefore(string text, int valueOffset)
    {
        var i = text.LastIndexOf('=', Math.Max(0, valueOffset - 1));
        if (i < 0)
            return "";
        var end = i;
        while (end > 0 && char.IsWhiteSpace(text[end - 1]))
            end--;
        var start = end;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '.' or ':' or '_'))
            start--;
        return text[start..end];
    }
}
