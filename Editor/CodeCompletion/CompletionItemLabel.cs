using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Views;

namespace AXamlIDE.Editor.CodeCompletion;

/// <summary>
/// A completion row's text (Styles/EditorStyles.axaml's CompletionList template): the item's name with the letters
/// that match what was typed in bold and the theme's highlight colour (CompletionMatch), as Visual Studio shows them,
/// then its note dimmed. What was typed is <see cref="QueryProperty"/>, set once on the list and inherited by every row.
/// Items that aren't ours show their Content as text.
/// </summary>
public sealed class CompletionItemLabel : TextBlock
{
    public static readonly StyledProperty<object?> ItemProperty =
        AvaloniaProperty.Register<CompletionItemLabel, object?>(nameof(Item));

    /// <summary>The text typed so far for this list: set on the CompletionList, inherited by its rows.</summary>
    public static readonly AttachedProperty<string> QueryProperty =
        AvaloniaProperty.RegisterAttached<CompletionItemLabel, Control, string>("Query", "", inherits: true);

    public static void SetQuery(Control control, string value) => control.SetValue(QueryProperty, value);

    static CompletionItemLabel()
    {
        ItemProperty.Changed.AddClassHandler<CompletionItemLabel>((label, _) => label.Rebuild());
        QueryProperty.Changed.AddClassHandler<CompletionItemLabel>((label, _) => label.Rebuild());
    }

    public object? Item
    {
        get => GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    private void Rebuild()
    {
        Inlines?.Clear();
        if (Item is not ISymbolCompletionData item)
        {
            Text = (Item as AvaloniaEdit.CodeCompletion.ICompletionData)?.Content?.ToString();
            return;
        }

        Text = null;
        var inlines = Inlines ??= [];
        var label = item.Label;
        var highlight = ThemeBrushes.Get("CompletionListHighlightBrush");
        var at = 0;
        foreach (var (start, length) in CompletionMatch.Spans(label, GetValue(QueryProperty)))
        {
            if (start > at)
                inlines.Add(new Run(label[at..start]));
            inlines.Add(new Run(label.Substring(start, length)) { FontWeight = FontWeight.Bold, Foreground = highlight });
            at = start + length;
        }
        if (at < label.Length)
            inlines.Add(new Run(label[at..]));
        if (item.LabelNote is { } note)
            inlines.Add(new Run("  " + note) { Foreground = ThemeBrushes.Get("CompletionDetailForegroundBrush") });
    }
}
