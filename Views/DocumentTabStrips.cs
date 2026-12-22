using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AXamlIDE.Services.Settings;
using Dock.Avalonia.Controls;

namespace AXamlIDE.Views;

/// <summary>
/// The document tab strips when there are more tabs than fit. In one row (the default), the strip's scroll arrows and
/// the mouse wheel move a whole tab at a time, so the next hidden tab comes fully into view (Dock's ScrollViewer moved
/// a few pixels per click). With Settings > Navigation > Wrap tabs onto more rows, the tabs wrap instead of scrolling.
/// The list of every open tab at the strip's end is in Styles/DockStyles.axaml. Hooked to every DocumentTabStrip
/// as its template is applied, floating windows included.
/// </summary>
public sealed class DocumentTabStrips
{
    private readonly IEditorSettings _settings;
    private readonly List<WeakReference<DocumentTabStrip>> _strips = [];
    private static readonly FuncTemplate<Panel?> WrapPanelTemplate = new(() => new WrapPanel());

    public DocumentTabStrips(IEditorSettings settings)
    {
        _settings = settings;
        settings.PropertyChanged += OnSettingsChanged;
    }

    /// <summary>Start hooking document tab strips (call once at startup).</summary>
    public void Install()
        => TemplatedControl.TemplateAppliedEvent.AddClassHandler<DocumentTabStrip>((strip, e) => Attach(strip, e.NameScope));

    private void Attach(DocumentTabStrip strip, INameScope names)
    {
        if (names.Find<ScrollViewer>("PART_ScrollViewer") is not { } scroller)
            return;
        _strips.RemoveAll(weak => !weak.TryGetTarget(out _));
        _strips.Add(new WeakReference<DocumentTabStrip>(strip));

        // The arrows (the ScrollViewer's own repeat buttons, not the tabs' close and pin buttons): a click steps one
        // tab. Handled here, so the button's own small scroll doesn't run.
        scroller.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is not RepeatButton button || button.FindAncestorOfType<DocumentTabStripItem>() is not null || IsWrapping)
                return;
            var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, 0), scroller)?.X ?? 0;
            Step(scroller, forward: centre > scroller.Bounds.Width / 2);
            e.Handled = true;
        });
        // The wheel over the tabs: one tab per notch, either way of turning it.
        scroller.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            if (IsWrapping)
                return;
            var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? -e.Delta.X : e.Delta.Y;
            if (delta == 0)
                return;
            Step(scroller, forward: delta < 0);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        Apply(strip, scroller);
    }

    private bool IsWrapping => _settings.Features.WrapDocumentTabs;

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IEditorSettings.Features))
            return;
        foreach (var weak in _strips.ToList())
        {
            if (weak.TryGetTarget(out var strip)
                && strip.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(s => s.Name == "PART_ScrollViewer") is { } scroller)
                Apply(strip, scroller);
        }
    }

    /// <summary>Wrap: a WrapPanel and no sideways scrolling. One row: the theme's own panel and scrolling back.</summary>
    private void Apply(DocumentTabStrip strip, ScrollViewer scroller)
    {
        if (IsWrapping)
        {
            strip.ItemsPanel = WrapPanelTemplate;
            scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            scroller.Offset = default;
        }
        else
        {
            strip.ClearValue(ItemsControl.ItemsPanelProperty);
            scroller.ClearValue(ScrollViewer.HorizontalScrollBarVisibilityProperty);
        }
    }

    /// <summary>Scroll so the next tab cut off on that side shows whole, against the edge.</summary>
    private static void Step(ScrollViewer scroller, bool forward)
    {
        if (scroller.Content is not Visual content)
            return;
        var left = scroller.Offset.X;
        var right = left + scroller.Viewport.Width;
        var tabs = content.GetVisualDescendants().OfType<DocumentTabStripItem>()
            .Select(tab => (Start: tab.TranslatePoint(default, content)?.X ?? 0, tab.Bounds.Width))
            .OrderBy(tab => tab.Start)
            .ToList();
        double? target = forward
            ? tabs.Where(tab => tab.Start + tab.Width > right + 1).Select(tab => (double?)(tab.Start + tab.Width - scroller.Viewport.Width)).FirstOrDefault()
            : tabs.Where(tab => tab.Start < left - 1).Select(tab => (double?)tab.Start).LastOrDefault();
        if (target is { } x)
            scroller.Offset = new Vector(Math.Clamp(x, 0, Math.Max(0, scroller.Extent.Width - scroller.Viewport.Width)), scroller.Offset.Y);
    }
}
