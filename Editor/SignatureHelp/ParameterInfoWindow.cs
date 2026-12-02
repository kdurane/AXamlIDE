using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Layout;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace AXamlIDE.Editor.SignatureHelp;

/// <summary>
/// Parameter info's popup, above the line being typed on (as VS and Rider place it), so it doesn't cover the
/// completion list that opens below the line. AvaloniaEdit only places these windows below the line, and puts the
/// popup back there whenever the editor scrolls, so every placement it makes is moved up by the line's height.
/// Where there's no room above (the first line on screen), the popup flips below as usual.
///
/// It's also sized for the largest overload (<see cref="FitAllOverloads"/>), so paging through them never resizes
/// it: the arrows stay under the pointer, and the header isn't cut while the popup's own window catches up.
/// </summary>
public sealed class ParameterInfoWindow : OverloadInsightWindow
{
    private readonly double _lineHeight;
    private bool _moving;

    public ParameterInfoWindow(TextArea textArea) : base(textArea)
    {
        var textView = textArea.TextView;
        var position = new TextViewPosition(textArea.Document.GetLocation(StartOffset));
        _lineHeight = textView.GetVisualPosition(position, VisualYPosition.LineBottom).Y
                      - textView.GetVisualPosition(position, VisualYPosition.TextTop).Y;
        PlacementGravity = PopupGravity.TopRight;
        _moving = true;
        VerticalOffset -= _lineHeight;   // the placement the base constructor made (before _lineHeight was known)
        _moving = false;
    }

    /// <summary>Make the popup big enough for every overload (call once it's shown, and when the overloads change).</summary>
    public void FitAllOverloads()
    {
        if (Child is not Control viewer || Provider is not { Count: > 0 } provider)
            return;

        var shown = provider.SelectedIndex;
        viewer.MinWidth = 0;
        viewer.MinHeight = 0;
        var largest = new Size();
        for (var i = 0; i < provider.Count; i++)
        {
            provider.SelectedIndex = i;
            // A control whose own measure is still valid answers from its cache without asking its children,
            // so everything between the viewer and the new text is invalidated, not just the text.
            viewer.InvalidateMeasure();
            foreach (var descendant in viewer.GetVisualDescendants().OfType<Layoutable>())
                descendant.InvalidateMeasure();
            viewer.Measure(Size.Infinity);   // the viewer's MaxWidth (Styles/OverloadViewerTheme.axaml) makes it wrap
            largest = new Size(Math.Max(largest.Width, viewer.DesiredSize.Width), Math.Max(largest.Height, viewer.DesiredSize.Height));
        }
        provider.SelectedIndex = shown;
        viewer.MinWidth = largest.Width;
        viewer.MinHeight = largest.Height;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != VerticalOffsetProperty || _moving)
            return;
        _moving = true;
        VerticalOffset -= _lineHeight;
        _moving = false;
    }
}
