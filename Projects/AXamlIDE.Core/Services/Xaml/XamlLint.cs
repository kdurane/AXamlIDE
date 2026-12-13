using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AXamlIDE.Services.ColorValues;
using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Services.Xaml;

/// <summary>Which of <see cref="XamlLint"/>'s checks run (Settings &gt; Text Editor &gt; AXAML).</summary>
public sealed record XamlLintRules(bool MissingDataType, bool HardcodedColors, bool IconButtonNames)
{
    public static readonly XamlLintRules All = new(true, true, true);
    public bool Any => MissingDataType || HardcodedColors || IconButtonNames;
}

/// <summary>A change to the text a quick fix makes: replace Start..End with NewText.</summary>
public sealed record XamlTextEdit(int Start, int End, string NewText);

/// <summary>A quick fix (Ctrl+.) for one of <see cref="XamlLint"/>'s findings.</summary>
public sealed record XamlQuickFix(string Title, IReadOnlyList<XamlTextEdit> Edits);

/// <summary>One finding, with where it is (offsets) and the fixes that need nothing but the text.</summary>
public sealed record XamlLintFinding(string Code, int Start, int End, int Severity, string Message, IReadOnlyList<XamlQuickFix> Fixes)
{
    /// <summary>For a missing x:DataType: the element the x:DataType would go on, when it's clear which.</summary>
    public XamlElement? DataTypeTarget { get; init; }

    /// <summary>For a hard-coded colour: the colour, so a theme resource with the same colour can be offered.</summary>
    public ArgbColor? Color { get; init; }
}

/// <summary>
/// The IDE's own AXAML checks for things Avalonia's compiler lets through (Rider has a few of the same):
///   - AX1001: a {Binding} with no x:DataType above it. It isn't compiled, so a typo in its path is only found at
///     runtime, silently, and it's resolved by reflection. A warning;
///   - AX1002: a colour written into a view (Background="#2D2D30") rather than taken from a theme resource, so the
///     view doesn't follow the light or dark theme. Information;
///   - AX1003: a button whose only content is an icon, with no AutomationProperties.Name: a screen reader has
///     nothing to say for it. Information.
/// Text only (no metadata), so they're there as soon as a file opens. Style and resource files are left alone:
/// colours and bindings there are the point.
/// </summary>
public static class XamlLint
{
    public const string MissingDataTypeCode = "AX1001";
    public const string HardcodedColorCode = "AX1002";
    public const string IconButtonNameCode = "AX1003";

    public static IReadOnlyList<XamlLintFinding> Find(string text, XamlLintRules rules)
    {
        if (!rules.Any)
            return [];
        var roots = XamlElementTree.Parse(text);
        var found = new List<XamlLintFinding>();
        foreach (var element in roots.SelectMany(root => root.DescendantsAndSelf()))
        {
            if (rules.MissingDataType)
                MissingDataType(text, element, found);
            if (rules.HardcodedColors)
                HardcodedColors(element, found);
            if (rules.IconButtonNames)
                IconButtonName(text, element, found);
        }
        return found;
    }

    /// <summary>The findings as diagnostics, with their code in the raw JSON (Problems lists it).</summary>
    public static IReadOnlyList<LspDiagnostic> ToDiagnostics(string text, IEnumerable<XamlLintFinding> findings)
    {
        var lines = new XamlLineMap(text);
        return [.. findings.Select(finding =>
            lines.Diagnostic(finding.Start, finding.End, finding.Severity, finding.Message, Raw(finding.Code)))];
    }

    private static readonly Dictionary<string, JsonElement> RawByCode = [];

    private static JsonElement Raw(string code)
    {
        lock (RawByCode)
        {
            if (!RawByCode.TryGetValue(code, out var raw))
                RawByCode[code] = raw = JsonDocument.Parse($"{{\"code\":\"{code}\",\"source\":\"AXamlIDE\"}}").RootElement.Clone();
            return raw;
        }
    }

    // ------------------------------------------------------------------ AX1001: binding without x:DataType

    private static void MissingDataType(string text, XamlElement element, List<XamlLintFinding> found)
    {
        foreach (var attribute in element.Attributes)
        {
            if (attribute is not { Value: { } value, ValueStart: >= 0 } || IsDesignOnly(attribute.Name)
                || BindingKeyword(value) is not { } keyword || HasExplicitSource(value))
                continue;
            if (InStyleOrTemplate(element) || IsDesignOnly(element.Name) || element.Ancestors().Any(a => IsDesignOnly(a.Name)))
                continue;
            if (DataTypeScope(element) is not ScopeKind.Missing)
                continue;

            var start = attribute.ValueStart + value.IndexOf(keyword, StringComparison.Ordinal);
            var target = DataTypeTargetFor(element);
            var fixes = target is not null && DesignDataType(target) is { } designType
                ? [AddDataTypeFix(text, target, designType, xmlns: null)]
                : Array.Empty<XamlQuickFix>();
            found.Add(new XamlLintFinding(MissingDataTypeCode, start, start + keyword.Length, LspDiagnosticSeverity.Warning,
                "No x:DataType for this binding: it isn't compiled, so a mistake in its path only shows at runtime "
                + "(silently), and it's resolved by reflection. Add x:DataType (above it, or on the root).", fixes)
            {
                DataTypeTarget = target
            });
        }
    }

    /// <summary>"Binding" or "CompiledBinding" when the value is one ({ReflectionBinding} is reflection on purpose).</summary>
    private static string? BindingKeyword(string value)
    {
        var trimmed = value.AsSpan().TrimStart();
        if (!trimmed.StartsWith("{"))
            return null;
        var name = trimmed[1..].TrimStart();
        var end = 0;
        while (end < name.Length && (char.IsLetterOrDigit(name[end]) || name[end] == ':'))
            end++;
        return name[..end] switch
        {
            "Binding" => "Binding",
            "CompiledBinding" => "CompiledBinding",
            _ => null
        };
    }

    /// <summary>A binding to something other than the DataContext doesn't use x:DataType: Source, ElementName, #name, $parent...</summary>
    private static bool HasExplicitSource(string value)
    {
        foreach (var word in new[] { "Source=", "ElementName=", "RelativeSource=" })
            if (value.Contains(word, StringComparison.Ordinal))
                return true;
        var open = value.IndexOf("Binding", StringComparison.Ordinal) + "Binding".Length;
        var path = value.AsSpan(open).TrimStart();
        if (path.StartsWith("Path="))
            path = path["Path=".Length..].TrimStart();
        return path.Length > 0 && path[0] is '#' or '$';
    }

    private enum ScopeKind { Missing, Typed, Reflection }

    /// <summary>What decides this element's bindings: an x:DataType (or a DataTemplate's DataType), x:CompileBindings="False", or nothing.</summary>
    private static ScopeKind DataTypeScope(XamlElement element)
    {
        for (var current = element; current is not null; current = current.Parent)
        {
            if (current.AttributeByLocalName("CompileBindings") is { Value: { } compile } && current.Attribute("x:CompileBindings") is not null)
            {
                if (compile.Trim().Equals("False", StringComparison.OrdinalIgnoreCase))
                    return ScopeKind.Reflection;
            }
            if (current.Attribute("x:DataType") is not null)
                return ScopeKind.Typed;
            if (current.LocalName is "DataTemplate" or "TreeDataTemplate" && current.Attribute("DataType") is not null)
                return ScopeKind.Typed;
        }
        return ScopeKind.Missing;
    }

    /// <summary>
    /// Where the missing x:DataType goes: the root, when nothing between it and the binding sets its own data (a
    /// DataTemplate's items are something else). Null when a template is in the way.
    /// </summary>
    private static XamlElement? DataTypeTargetFor(XamlElement element)
    {
        XamlElement root = element;
        for (var current = element; current is not null; current = current.Parent)
        {
            if (current.LocalName is "DataTemplate" or "TreeDataTemplate" or "ItemsPanelTemplate")
                return null;
            root = current;
        }
        return root;
    }

    /// <summary>
    /// The view model the designer is told about, written as it's referenced: &lt;Design.DataContext&gt;&lt;vm:MainViewModel/&gt;
    /// (Avalonia's templates) or d:DataContext="{d:DesignInstance vm:MainViewModel}".
    /// </summary>
    public static string? DesignDataType(XamlElement root)
    {
        foreach (var child in root.Children)
            if (child.LocalName == "Design.DataContext" && child.Children.FirstOrDefault() is { } instance
                && !instance.IsPropertyElement && !instance.Name.StartsWith("x:", StringComparison.Ordinal))
                return instance.Name;

        if (root.AttributeByLocalName("DataContext") is { Value: { } value } attribute && IsDesignOnly(attribute.Name)
            && value.Contains("DesignInstance", StringComparison.Ordinal))
        {
            var rest = value[(value.IndexOf("DesignInstance", StringComparison.Ordinal) + "DesignInstance".Length)..];
            foreach (var part in rest.TrimEnd('}', ' ').Split(','))
            {
                var item = part.Trim();
                if (item.StartsWith("Type=", StringComparison.Ordinal))
                    item = item["Type=".Length..].Trim();
                if (item.Contains('=') || item.Length == 0)
                    continue;
                return item.StartsWith("{x:Type", StringComparison.Ordinal)
                    ? item["{x:Type".Length..].Trim().TrimEnd('}').Trim()
                    : item;
            }
        }
        return null;
    }

    /// <summary>
    /// Add x:DataType="<paramref name="typeName"/>" to <paramref name="target"/>'s start tag, after its x:Class when
    /// it has one (else at the end), with an xmlns for the type's namespace when one must be declared.
    /// </summary>
    /// <param name="xmlns">("vm", "using:MyApp.ViewModels") to declare as well, or null.</param>
    public static XamlQuickFix AddDataTypeFix(string text, XamlElement target, string typeName, (string Prefix, string Uri)? xmlns)
    {
        var after = target.Attribute("x:Class") is { ValueStart: >= 0, Value: { } classValue } xClass
            ? xClass.ValueStart + classValue.Length + 1
            : AttributesEnd(text, target);
        var insert = xmlns is var (prefix, uri)
            ? $" xmlns:{prefix}=\"{uri}\" x:DataType=\"{typeName}\""
            : $" x:DataType=\"{typeName}\"";
        return new XamlQuickFix($"Add x:DataType=\"{typeName}\"", [new XamlTextEdit(after, after, insert)]);
    }

    /// <summary>Just after the start tag's last attribute (before any whitespace, "/" and "&gt;").</summary>
    private static int AttributesEnd(string text, XamlElement element)
    {
        var end = element.StartTagEnd;
        if (end > element.Start && end <= text.Length && text[end - 1] == '>')
            end--;
        if (end > element.Start && text[end - 1] == '/')
            end--;
        while (end > element.Start && char.IsWhiteSpace(text[end - 1]))
            end--;
        return end;
    }

    // ------------------------------------------------------------------ AX1002: hard-coded colours

    // Property names that take a brush or colour, by how they end: Background, BorderBrush, Fill, GradientStop.Color...
    private static readonly string[] ColorPropertyEndings = ["Background", "Foreground", "Brush", "Fill", "Stroke", "Color", "Mask"];

    private static void HardcodedColors(XamlElement element, List<XamlLintFinding> found)
    {
        if (InResources(element) || IsDesignOnly(element.Name) || element.Ancestors().Any(a => IsDesignOnly(a.Name)))
            return;
        foreach (var attribute in element.Attributes)
        {
            if (attribute is not { Value: { } value, ValueStart: >= 0 } || IsDesignOnly(attribute.Name)
                || attribute.Name.StartsWith("xmlns", StringComparison.Ordinal) || !IsColorProperty(attribute.Name))
                continue;
            var trimmed = value.Trim();
            if (trimmed.Length == 0 || trimmed.Equals("Transparent", StringComparison.OrdinalIgnoreCase))
                continue;
            ArgbColor color;
            if (!(trimmed.StartsWith('#') ? ColorLiterals.TryParseHex(trimmed, out color) : NamedColors.TryGet(trimmed, out color)))
                continue;

            var start = attribute.ValueStart + value.IndexOf(trimmed, StringComparison.Ordinal);
            found.Add(new XamlLintFinding(HardcodedColorCode, start, start + trimmed.Length, LspDiagnosticSeverity.Information,
                $"Hard-coded colour '{trimmed}': it stays the same in the light and dark themes. Use a theme resource "
                + "({DynamicResource ...}) instead.", [])
            {
                Color = color
            });
        }
    }

    private static bool IsColorProperty(string attributeName)
    {
        var local = attributeName[(attributeName.LastIndexOf('.') + 1)..];
        foreach (var ending in ColorPropertyEndings)
            if (local.EndsWith(ending, StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>Inside a resource dictionary, a style or a theme (or a style file): where colours are meant to be written.</summary>
    private static bool InResources(XamlElement element)
    {
        for (var current = element; current is not null; current = current.Parent)
        {
            var name = current.LocalName;
            if (name is "ResourceDictionary" or "Styles" or "Style" or "ControlTheme" or "ThemeDictionaries" or "Application"
                || name.EndsWith(".Resources", StringComparison.Ordinal) || name.EndsWith(".Styles", StringComparison.Ordinal)
                || current.Attribute("x:Key") is not null)
                return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ AX1003: icon-only buttons

    private static readonly HashSet<string> ButtonTypes =
        ["Button", "ToggleButton", "RepeatButton", "SplitButton", "ToggleSplitButton", "DropDownButton"];

    // Content that a screen reader can read out (or a name to read from).
    private static readonly HashSet<string> TextElements =
        ["TextBlock", "SelectableTextBlock", "Label", "AccessText", "TextBox", "Run", "Span", "Bold", "Italic", "Underline"];

    private static void IconButtonName(string text, XamlElement element, List<XamlLintFinding> found)
    {
        if (!ButtonTypes.Contains(element.LocalName) || element.Attribute("Content") is not null
            || element.Attribute("AutomationProperties.Name") is not null || element.Attribute("AutomationProperties.LabeledBy") is not null
            || InStyleOrTemplate(element))
            return;

        var content = ContentElements(element).ToList();
        if (content.Count == 0 || HasText(text, element) || content.Any(c => c.DescendantsAndSelf().Any(d => TextElements.Contains(d.LocalName))))
            return;   // empty (a style fills it), or there's text to read

        var nameStart = element.Start + 1;
        var fixes = new List<XamlQuickFix>();
        if (element.Attribute("ToolTip.Tip") is { Value: { Length: > 0 } tip, ValueStart: >= 0 } tooltip && !tip.TrimStart().StartsWith('{'))
        {
            var after = tooltip.ValueStart + tip.Length + 1;
            fixes.Add(new XamlQuickFix($"Add AutomationProperties.Name=\"{tip}\" (from the tooltip)",
                [new XamlTextEdit(after, after, $" AutomationProperties.Name=\"{tip}\"")]));
        }
        found.Add(new XamlLintFinding(IconButtonNameCode, nameStart, nameStart + element.Name.Length, LspDiagnosticSeverity.Information,
            $"This {element.LocalName} shows only an icon, so a screen reader has nothing to say for it. "
            + "Add AutomationProperties.Name.", fixes));
    }

    /// <summary>The button's content elements: its children that aren't property elements, and what's in &lt;Button.Content&gt;.</summary>
    private static IEnumerable<XamlElement> ContentElements(XamlElement button)
    {
        foreach (var child in button.Children)
        {
            if (!child.IsPropertyElement)
                yield return child;
            else if (child.LocalName.EndsWith(".Content", StringComparison.Ordinal))
                foreach (var inner in child.Children)
                    yield return inner;
        }
    }

    /// <summary>Text written straight inside the element (&lt;Button&gt;Save&lt;/Button&gt;).</summary>
    private static bool HasText(string text, XamlElement element)
    {
        if (element.IsSelfClosing)
            return false;
        var position = element.StartTagEnd;
        foreach (var child in element.Children)
        {
            if (!IsBlank(text, position, child.Start))
                return true;
            position = child.End;
        }
        // Up to its end tag: the last '<' before its end (or the end, when it was never closed).
        var close = element.End - 1;
        while (close >= position && text[close] != '<')
            close--;
        return !IsBlank(text, position, close >= position ? close : element.End);
    }

    private static bool IsBlank(string text, int start, int end)
    {
        for (var i = start; i < end && i < text.Length; i++)
            if (!char.IsWhiteSpace(text[i]))
                return false;
        return true;
    }

    // ------------------------------------------------------------------ shared

    private static bool InStyleOrTemplate(XamlElement element)
    {
        for (var current = element; current is not null; current = current.Parent)
            if (current.LocalName is "Style" or "ControlTheme" or "ControlTemplate" or "Styles" || current.LocalName.EndsWith(".Styles", StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>Only for the designer: d:DesignWidth, &lt;Design.DataContext&gt;, Design.PreviewWith.</summary>
    private static bool IsDesignOnly(string name)
        => name.StartsWith("d:", StringComparison.Ordinal) || name.StartsWith("Design.", StringComparison.Ordinal);
}
