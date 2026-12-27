using System;
using Avalonia;
using Avalonia.Controls;
using AvaloniaEdit.Rendering;
using AXamlIDE.Services.Debugging;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Editor;
using AXamlIDE.ViewModels;
using AXamlIDE.Views;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.Editor.Debugging;

/// <summary>
/// The Exception Helper in this editor: when the debugger stops on an exception in the file shown, the
/// card (Views/ExceptionHelperView) sits under the line that threw, from the line's first character, and scrolls
/// with it. It's drawn in the editor's overlay rather than a popup: a popup is a window of its own, which would
/// stay on top of the program you're debugging when you switch to it. Closed with its button, or by going on.
/// </summary>
public sealed class ExceptionHelperController : IDisposable
{
    private readonly EditorContext _ctx;
    private readonly DebugSnapshotTracker _snapshots;
    private readonly Canvas _overlay;
    private readonly IMessenger _messenger;
    private readonly IClipboardService _clipboard;
    private readonly IDialogService _dialogs;
    private StopSnapshot? _shownFor;    // the stop the card is for
    private StopSnapshot? _closedFor;   // the stop whose card was closed: it doesn't come back until the next stop
    private ExceptionHelperView? _card;
    private int _line;

    /// <param name="overlay">Over the editor (EditorPaneView.axaml), clipped to it, letting clicks through elsewhere.</param>
    public ExceptionHelperController(EditorContext ctx, DebugSnapshotTracker snapshots, Canvas overlay,
        IMessenger messenger, IClipboardService clipboard, IDialogService dialogs)
    {
        _ctx = ctx;
        _snapshots = snapshots;
        _overlay = overlay;
        _messenger = messenger;
        _clipboard = clipboard;
        _dialogs = dialogs;

        snapshots.Changed += Apply;
        ctx.Attached += _ => Apply();
        ctx.Editor.TextArea.TextView.VisualLinesChanged += (_, _) => Place();
        overlay.SizeChanged += (_, _) => Place();
    }

    /// <summary>The editor is closing: let go of the debugger's stops (they live as long as the app).</summary>
    public void Dispose()
    {
        _snapshots.Changed -= Apply;
        Hide();
    }

    private void Apply()
    {
        var stop = _snapshots.Current;
        var show = stop is { Exception: { } exception, Top: { Path: { } path } top }
                   && !ReferenceEquals(stop, _closedFor)
                   && _snapshots.SelectedFrame == top   // hidden while another frame is looked at
                   && string.Equals(path, _ctx.Active?.Path, StringComparison.Ordinal);
        if (!show)
        {
            Hide();
            return;
        }
        if (ReferenceEquals(stop, _shownFor) && _card is not null)
        {
            Place();
            return;
        }

        Hide();
        _shownFor = stop;
        _line = stop!.Top!.Line;
        _card = new ExceptionHelperView
        {
            DataContext = new ExceptionHelperViewModel(stop.Exception!, _messenger, _clipboard, _dialogs, () =>
            {
                _closedFor = _shownFor;
                Hide();
            }),
            FontSize = Math.Max(_ctx.Editor.FontSize - 1, 10)
        };
        _overlay.Children.Add(_card);
        Place();
    }

    private void Hide()
    {
        if (_card is not null)
            _overlay.Children.Remove(_card);
        _card = null;
        _shownFor = null;
    }

    /// <summary>Under the line, from its first non-blank character; hidden while the line is scrolled out of view.</summary>
    private void Place()
    {
        if (_card is null || _ctx.Active is not { } document || _line < 1 || _line > document.Document.LineCount)
            return;
        var textView = _ctx.Editor.TextArea.TextView;
        if (!textView.VisualLinesValid || textView.GetVisualLine(_line) is not { } visualLine)
        {
            _card.IsVisible = false;
            return;
        }

        var line = document.Document.GetLineByNumber(_line);
        var text = document.Document.GetText(line);
        var indent = text.Length - text.TrimStart().Length;
        var position = textView.GetVisualPosition(new AvaloniaEdit.TextViewPosition(_line, indent + 1), VisualYPosition.LineBottom)
                       - textView.ScrollOffset;
        if (textView.TranslatePoint(position, _overlay) is not { } point)
            return;

        _card.Measure(Size.Infinity);
        var width = Math.Min(_card.DesiredSize.Width, _overlay.Bounds.Width - 8);
        var left = Math.Max(4, Math.Min(point.X, _overlay.Bounds.Width - width - 4));
        Canvas.SetLeft(_card, left);
        Canvas.SetTop(_card, point.Y + 2);
        _card.IsVisible = visualLine.VisualTop - textView.ScrollOffset.Y < textView.Bounds.Height;
    }
}
