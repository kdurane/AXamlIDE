using System;
using System.Collections.Generic;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Services.Languages;

/// <summary>
/// Debounced didChange sync for one document. The range is worked out in Changing, while the document is still in
/// its pre-edit state and GetLocation gives the range LSP wants, but only queued in Changed, once the edit has
/// really happened. An edit that Changing saw and Changed didn't (a handler threw part-way through) may or may not
/// have been applied, so the next send is the whole text, as is the send on save: the server can never drift from
/// the editor for longer than that. Full-text sync throughout if the server doesn't advertise incremental.
/// </summary>
public sealed class DocumentSync : IDisposable
{
    private readonly TextDocument _doc;
    private readonly ILspSender _sender;
    private readonly string _uri;
    private readonly DispatcherTimer _timer;
    private readonly List<ContentChange> _pending = [];
    private ContentChange? _changing;   // seen by Changing, waiting for Changed
    private bool _resync;               // an edit went missing: send the whole text next
    private bool _disposed;

    /// <summary>Version of the last text sent to the server (didOpen was version 1).</summary>
    public int Version { get; private set; } = 1;
    public bool HasPendingChanges => _pending.Count > 0;

    /// <summary>The edits since each version sent, to move a late result onto the current text.</summary>
    public TextChangeHistory History { get; } = new();

    /// <summary>Raised after a batch of edits has been sent to the server.</summary>
    public event Action? Flushed;

    public DocumentSync(TextDocument doc, ILspSender sender, string uri)
    {
        _doc = doc;
        _sender = sender;
        _uri = uri;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _timer.Tick += (_, _) => Flush();

        _doc.Changing += OnChanging;
        _doc.Changed += OnChanged;
    }

    private void OnChanging(object? sender, DocumentChangeEventArgs e)
    {
        if (_disposed) return;

        // AvaloniaEdit locations are 1-based; LSP is 0-based.
        var start = _doc.GetLocation(e.Offset);
        var end = _doc.GetLocation(e.Offset + e.RemovalLength);

        if (_changing is not null)
            _resync = true;   // the last edit never finished: whether it changed the text or not, resend it all
        _changing = new ContentChange(
            start.Line - 1, start.Column - 1,
            end.Line - 1, end.Column - 1,
            e.InsertedText.Text);
    }

    private void OnChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (_disposed || _changing is not { } change) return;
        _changing = null;
        _pending.Add(change);
        History.Add(change);

        _timer.Stop();
        _timer.Start();   // restart debounce
    }

    /// <summary>Send the edits waiting to go; <paramref name="wholeText"/> sends the whole text instead, even with none waiting.</summary>
    public void Flush(bool wholeText = false)
    {
        _timer.Stop();
        if (_disposed || (_pending.Count == 0 && !_resync && !wholeText)) return;

        Version++;

        if (_sender.SupportsIncrementalSync && !_resync && !wholeText)
            _sender.DidChange(_uri, Version, [.. _pending]);
        else
            _sender.DidChangeFull(_uri, Version, _doc.Text);
        _resync = false;

        _pending.Clear();
        History.Sent(Version);
        Flushed?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        _doc.Changing -= OnChanging;
        _doc.Changed -= OnChanged;
        _timer.Stop();
    }
}
