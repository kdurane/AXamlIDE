using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using AvaloniaEdit.CodeCompletion;
using AXamlIDE.Services.Lsp;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AXamlIDE.Editor.CodeCompletion;

/// <summary>
/// Visual Studio's filters under the completion list (the DataContext of its template, Styles/EditorStyles.axaml):
/// a toggle per kind the language has (classes, methods, properties...), all shown as in VS, those with nothing in
/// the list dimmed. With some on, only those kinds show; with none on, everything does. It owns the full item list and gives the CompletionList the filtered one, which
/// AvaloniaEdit then filters again by what's typed.
/// </summary>
public sealed partial class CompletionKindFilters : ObservableObject
{
    /// <summary>
    /// The kinds that get a filter, in Visual Studio's order: icon key's last part, tooltip, and the letter that
    /// toggles it with Alt while the list is open (VS's, where it has one; none is '\0').
    /// </summary>
    private static readonly (string Kind, string Name, char Key)[] Order =
    [
        ("Namespace", "Namespaces", 'N'), ("Class", "Classes", 'C'), ("Interface", "Interfaces", 'I'),
        ("Struct", "Structures", 'S'), ("Enum", "Enums", 'E'), ("Method", "Methods", 'M'), ("Property", "Properties", 'P'),
        ("Event", "Events", 'V'), ("Field", "Fields", 'F'), ("Variable", "Locals and parameters", 'L'),
        ("Constant", "Constants", 'O'), ("EnumMember", "Enum members", 'U'), ("Parameter", "Type parameters", '\0'),
        ("Operator", "Operators", '\0'), ("Keyword", "Keywords", 'K'), ("Snippet", "Snippets", 'T')
    ];

    /// <summary>What the AXAML engine's items can be (SymbolIcons.ForXamlKind), plus snippets.</summary>
    private static readonly HashSet<string> AxamlKinds = ["Namespace", "Class", "Property", "Event", "EnumMember", "Snippet"];

    private readonly CompletionList _list;
    private List<ICompletionData> _all = [];
    private bool _applying;

    public CompletionKindFilters(CompletionList list, string languageId)
    {
        _list = list;
        foreach (var (kind, name, key) in Order.Where(entry => languageId != LanguageIds.Axaml || AxamlKinds.Contains(entry.Kind)))
        {
            var filter = new CompletionKindFilter(kind, name, key);
            filter.Changed += Apply;
            Kinds.Add(filter);
        }
    }

    /// <summary>One toggle per kind the language has; <see cref="CompletionKindFilter.IsPresent"/> says which are in the list.</summary>
    public ObservableCollection<CompletionKindFilter> Kinds { get; } = [];

    /// <summary>The bar shows only when there's a choice (two kinds or more).</summary>
    [ObservableProperty]
    public partial bool HasChoice { get; set; }

    /// <summary>What's typed, to filter by again once the kinds change.</summary>
    public string Query { get; set; } = "";

    /// <summary>
    /// The list's items (when it opens, or refilled with the server's new answer): the toggles of kinds now absent
    /// dim and go off (an absent kind left on would empty the list), the rest keep their state, and the list shows
    /// the items that pass.
    /// </summary>
    public void SetItems(IReadOnlyList<ICompletionData> items)
    {
        _all = [.. items];
        var present = _all.Select(KindOf).Where(kind => kind is not null).ToHashSet();
        _applying = true;   // one Apply below, not one per toggle turned off
        foreach (var filter in Kinds)
        {
            filter.IsPresent = present.Contains(filter.Kind);
            if (!filter.IsPresent)
                filter.IsOn = false;
        }
        _applying = false;
        HasChoice = Kinds.Count(filter => filter.IsPresent) > 1;
        Apply();
    }

    /// <summary>
    /// Alt+letter while the list is open: toggle that kind's filter (nothing for a dimmed one, but the key is still
    /// taken). False when the language has no filter with that letter.
    /// </summary>
    public bool Toggle(char key)
    {
        if (Kinds.FirstOrDefault(filter => filter.Key == char.ToUpperInvariant(key)) is not { } filter)
            return false;
        if (filter.IsPresent)
            filter.IsOn = !filter.IsOn;
        return true;
    }

    /// <summary>Give the list the items that pass, then filter by what's typed again (keeping the best match selected).</summary>
    private void Apply()
    {
        if (_applying)
            return;
        var on = Kinds.Where(filter => filter.IsOn).Select(filter => filter.Kind).ToHashSet();
        var data = _list.CompletionData;
        data.Clear();
        foreach (var item in on.Count == 0 ? _all : _all.Where(item => KindOf(item) is { } kind && on.Contains(kind)))
            data.Add(item);
        _list.SelectItem(Query.Length == 0 ? " " : "");   // SelectItem ignores the text it last filtered by
        _list.SelectItem(Query);
    }

    private static string? KindOf(ICompletionData item)
        => item is ISymbolCompletionData { IconKey: { } key } ? key[(key.LastIndexOf('.') + 1)..] : null;
}

/// <summary>One kind's toggle under the completion list.</summary>
public sealed partial class CompletionKindFilter(string kind, string name, char key) : ObservableObject
{
    public string Kind { get; } = kind;

    /// <summary>The letter that toggles it with Alt ('\0' for none).</summary>
    public char Key { get; } = key;

    /// <summary>Its icon (the same as the items').</summary>
    public string IconKey => "Icon.Symbol." + Kind;

    /// <summary>The tooltip: "Show only Methods (Alt+M)".</summary>
    public string ToolTip => Key == '\0' ? $"Show only {name}" : $"Show only {name} (Alt+{Key})";

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    /// <summary>The list has items of this kind; when not, the toggle is dimmed and does nothing.</summary>
    [ObservableProperty]
    public partial bool IsPresent { get; set; }

    public event Action? Changed;

    partial void OnIsOnChanged(bool value) => Changed?.Invoke();
}
