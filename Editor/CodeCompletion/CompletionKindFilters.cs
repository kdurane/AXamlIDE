using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using AvaloniaEdit.CodeCompletion;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AXamlIDE.Editor.CodeCompletion;

/// <summary>
/// Visual Studio's filters under the completion list (the DataContext of its template, Styles/EditorStyles.axaml):
/// a toggle per kind of item in the list (classes, methods, properties...). With some on, only those kinds show;
/// with none on, everything does. It owns the full item list and gives the CompletionList the filtered one, which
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

    private readonly CompletionList _list;
    private List<ICompletionData> _all = [];

    public CompletionKindFilters(CompletionList list) => _list = list;

    /// <summary>One toggle per kind present in the list.</summary>
    public ObservableCollection<CompletionKindFilter> Kinds { get; } = [];

    /// <summary>The bar shows only when there's a choice (two kinds or more).</summary>
    [ObservableProperty]
    public partial bool HasChoice { get; set; }

    /// <summary>What's typed, to filter by again once the kinds change.</summary>
    public string Query { get; set; } = "";

    /// <summary>
    /// The list's items (when it opens, or refilled with the server's new answer): the toggles follow the kinds now
    /// present, keeping those already on, and the list shows the ones that pass.
    /// </summary>
    public void SetItems(IReadOnlyList<ICompletionData> items)
    {
        _all = [.. items];
        var present = _all.Select(KindOf).Where(kind => kind is not null).ToHashSet();
        var on = Kinds.Where(filter => filter.IsOn).Select(filter => filter.Kind).ToHashSet();
        foreach (var filter in Kinds)
            filter.Changed -= Apply;
        Kinds.Clear();
        foreach (var (kind, name, key) in Order.Where(entry => present.Contains(entry.Kind)))
        {
            var filter = new CompletionKindFilter(kind, name, key) { IsOn = on.Contains(kind) };
            filter.Changed += Apply;
            Kinds.Add(filter);
        }
        HasChoice = Kinds.Count > 1;
        Apply();
    }

    /// <summary>Alt+letter while the list is open: toggle that kind's filter. False when no filter in the list has that letter.</summary>
    public bool Toggle(char key)
    {
        if (Kinds.FirstOrDefault(filter => filter.Key == char.ToUpperInvariant(key)) is not { } filter)
            return false;
        filter.IsOn = !filter.IsOn;
        return true;
    }

    /// <summary>Give the list the items that pass, then filter by what's typed again (keeping the best match selected).</summary>
    private void Apply()
    {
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

    public event Action? Changed;

    partial void OnIsOnChanged(bool value) => Changed?.Invoke();
}
