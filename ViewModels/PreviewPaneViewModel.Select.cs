using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.Messaging;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Preview;
using AXamlIDE.Shell;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Click-to-code, as in Visual Studio's XAML designer:
///  - in select mode (or with Ctrl), clicking the preview puts the caret on the element that made the control, and
///    hovering outlines the control under the mouse (<see cref="HoverBounds"/>);
///  - the other way, the control made by the element the caret is in is outlined (<see cref="SelectedBounds"/>).
/// The preview hook finds controls by Avalonia's XamlSourceInfo (line and column of the XAML it was sent);
/// <see cref="PreviewSource"/> maps those to the document as it was sent, and the document's versions map that to
/// its text now, so a click still lands right while the preview is a step behind the typing.
/// Questions go to the hook one at a time, and only the newest waiting one is asked next, so a fast mouse costs
/// one small request per answer, not one per move.
/// </summary>
public sealed partial class PreviewPaneViewModel
{
    private static readonly TimeSpan OutlineThrottle = TimeSpan.FromMilliseconds(100);

    private PreviewSource? _sentSource;         // what the host was last sent...
    private ITextSourceVersion? _sentVersion;   // ...and the document's version then
    private bool _isSelectMode;
    private Rect? _selectedBounds;
    private Rect? _hoverBounds;
    private Point? _hoverPoint;     // where the mouse is, while it's over the picture in select mode
    private bool _hoverAsking;
    private bool _hoverAgain;
    private bool _selectedAsking;
    private bool _selectedAgain;
    private int _caretOffset = -1;
    private bool _toldNoSource;
    private DispatcherTimer? _outlineTimer;

    /// <summary>Clicks select an element's code instead of going to the previewed page (VS's "Select Element").</summary>
    public bool IsSelectMode
    {
        get => _isSelectMode;
        set
        {
            if (!SetProperty(ref _isSelectMode, value))
                return;
            if (!value)
                SetHover(null);
        }
    }

    /// <summary>The control made by the element the caret is in, in the page's coordinates; null for none (or the root).</summary>
    public Rect? SelectedBounds
    {
        get => _selectedBounds;
        private set => SetProperty(ref _selectedBounds, value);
    }

    /// <summary>The control under the mouse in select mode, in the page's coordinates.</summary>
    public Rect? HoverBounds
    {
        get => _hoverBounds;
        private set => SetProperty(ref _hoverBounds, value);
    }

    /// <summary>Keep what was sent, to map the hook's positions back to the document.</summary>
    private void Sent(PreviewSource source, ITextSourceVersion version)
    {
        _sentSource = source;
        _sentVersion = version;
    }

    /// <summary>Put the caret on the element of the control at a point of the page (page coordinates, as for input).</summary>
    public async Task SelectAtAsync(Point point)
    {
        var found = await _process.HitTestAsync(point.X, point.Y);
        if (_isDisposed || found is null || _sentSource is not { } source || _sentVersion is not { } version)
            return;
        if (found.Kind == PreviewElementKind.NoSource)
        {
            TellNoSource();
            return;
        }

        var element = found.Kind == PreviewElementKind.Root
            ? source.Elements.FirstOrDefault()
            : source.ElementAt(found.Line, found.Column);
        if (element is null)
            return;

        var document = Document.Document;
        var start = Math.Min(element.NameStart, document.TextLength);
        var nameLength = element.QualifiedName.Length;
        if (!ReferenceEquals(version, document.Version) && version.BelongsToSameDocumentAs(document.Version))
            start = version.MoveOffsetTo(document.Version, start, AnchorMovementType.Default);
        Document.Reveal(start, Math.Min(nameLength, document.TextLength - start));
        QueueOutlines();
    }

    /// <summary>Outline the control under the mouse (select mode), or nothing when it's left the picture.</summary>
    public void HoverAt(Point? point)
    {
        _hoverPoint = point;
        if (point is null)
        {
            SetHover(null);
            return;
        }
        AskHoverAsync().Forget();
    }

    private void SetHover(Rect? bounds)
    {
        if (bounds is null)
            _hoverPoint = null;
        HoverBounds = bounds;
    }

    private async Task AskHoverAsync()
    {
        if (_hoverAsking)
        {
            _hoverAgain = true;
            return;
        }
        _hoverAsking = true;
        try
        {
            do
            {
                _hoverAgain = false;
                if (_hoverPoint is not { } point || !_isSelectMode)
                    return;
                var found = await _process.HitTestAsync(point.X, point.Y);
                if (_hoverPoint is null || !_isSelectMode || _isDisposed)
                    return;
                HoverBounds = found is { Kind: PreviewElementKind.Element or PreviewElementKind.Root } ? found.Bounds : null;
            } while (_hoverAgain);
        }
        finally
        {
            _hoverAsking = false;
        }
    }

    // ------------------------------------------------------------ the caret's element

    private void OnEditorStateChanged()
    {
        if (Document.CaretOffset == _caretOffset)
            return;   // another editor, or only the selection changed
        _caretOffset = Document.CaretOffset;
        QueueOutlines();
    }

    /// <summary>The caret moved or a new frame came (controls may have moved): look again, at most every 100 ms.</summary>
    private void QueueOutlines()
    {
        if (_isDisposed)
            return;
        if (_outlineTimer is null)
        {
            _outlineTimer = new DispatcherTimer { Interval = OutlineThrottle };
            _outlineTimer.Tick += (_, _) =>
            {
                _outlineTimer.Stop();
                AskSelectedAsync().Forget();
                if (_hoverPoint is not null)
                    AskHoverAsync().Forget();
            };
        }
        if (!_outlineTimer.IsEnabled)
            _outlineTimer.Start();
    }

    private async Task AskSelectedAsync()
    {
        if (_selectedAsking)
        {
            _selectedAgain = true;
            return;
        }
        _selectedAsking = true;
        try
        {
            do
            {
                _selectedAgain = false;
                if (CaretPositions() is not { } positions)
                {
                    SelectedBounds = null;
                    continue;
                }
                var found = await _process.FindAsync(positions);
                if (_isDisposed)
                    return;
                SelectedBounds = found is { Kind: PreviewElementKind.Element } ? found.Bounds : null;
            } while (_selectedAgain);
        }
        finally
        {
            _selectedAsking = false;
        }
    }

    /// <summary>
    /// The caret's element and its ancestors, as the hook knows them ("line:column", "root" for the root element), the
    /// caret taken back to the text that was sent. Null when the caret's in the root element itself (the whole page:
    /// no outline), or there's nothing sent to map to.
    /// </summary>
    private List<string>? CaretPositions()
    {
        if (_sentSource is not { } source || _sentVersion is not { } version || source.Elements.Count == 0)
            return null;
        var document = Document.Document;
        var offset = Math.Clamp(Document.CaretOffset, 0, document.TextLength);
        if (!ReferenceEquals(version, document.Version) && version.BelongsToSameDocumentAs(document.Version))
        {
            foreach (var change in version.GetChangesTo(document.Version).Reverse())
                offset = change.Invert().GetNewOffset(offset, AnchorMovementType.Default);
        }

        var positions = new List<string>();
        foreach (var element in source.Enclosing(Math.Clamp(offset, 0, source.Original.Length)))
        {
            if (ReferenceEquals(element, source.Elements[0]))
            {
                if (positions.Count == 0)
                    return null;
                positions.Add("root");
                break;
            }
            var (line, column) = source.SentPosition(element);
            positions.Add(FormattableString.Invariant($"{line}:{column}"));
        }
        return positions.Count > 0 ? positions : null;
    }

    private void TellNoSource()
    {
        if (_toldNoSource)
            return;
        _toldNoSource = true;
        _messenger.Send(new StatusMessage(
            "Click to code needs Avalonia 12.2 or later and a Debug build: the preview doesn't know where its controls came from."));
    }
}
