using System;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AXamlIDE.Editor.Highlighting;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Languages;
using AXamlIDE.Services.Settings;
using AXamlIDE.Services.Xaml;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.Editor;

/// <summary>
/// The hub every editor controller shares: the TextEditor, the active document, and the
/// document lifecycle events. It knows nothing about MainWindow or any view model.
/// Everything outside the editor is reached through a narrow interface or a message.
///
/// Call order (done by EditorPaneView.SetDocument):
///   Detach();                        // BEFORE Editor.Document is swapped (old doc still attached)
///   Editor.Document = doc.Document;
///   Attach(doc);                     // AFTER the swap (Attach(null) when no tab is open)
/// </summary>
public sealed class EditorContext(
    TextEditor editor,
    IEditorSettings settings,
    XamlLanguageService xaml,
    IDocumentHost documents,
    LanguageSessionService languages,
    IMessenger messenger,
    CodeHighlighter highlighter)
{
    private TextDocument? _hooked;

    public TextEditor Editor { get; } = editor;
    public IEditorSettings Settings { get; } = settings;
    public XamlLanguageService Xaml { get; } = xaml;

    /// <summary>Opens and activates documents (implemented by the main window).</summary>
    public IDocumentHost Documents { get; } = documents;

    public IMessenger Messenger { get; } = messenger;

    /// <summary>Language-server connections: <c>Languages.ConnectionFor(doc)</c> is null when a document has none.</summary>
    public LanguageSessionService Languages { get; } = languages;

    /// <summary>Colours code outside the editor in its theme: signatures in hover cards, parameter info and completion.</summary>
    public CodeHighlighter Highlighter { get; } = highlighter;

    /// <summary>Single place controllers report status.</summary>
    public void Status(string text) => Messenger.Send(new StatusMessage(text));

    /// <summary>
    /// The second view of a split editor: the same document as its tab's first view, but the document's saved view
    /// state (caret, scroll, folds) belongs to the first one, so this one keeps its own.
    /// </summary>
    public bool IsSplitView { get; set; }

    /// <summary>The document currently shown in the editor (null between Detach and Attach).</summary>
    public OpenDocument? Active { get; private set; }

    /// <summary>Raised before the editor swaps documents. Argument is the document being left.</summary>
    public event Action<OpenDocument?>? Detaching;

    /// <summary>Raised after the editor has the new document. Argument is null when no tab is open.</summary>
    public event Action<OpenDocument?>? Attached;

    /// <summary>Raised on every text change of the active document only.</summary>
    public event Action<OpenDocument>? TextChanged;

    /// <summary>
    /// A helper was switched on or off in the settings (<c>Settings.Features</c>). Raised by EditorPaneView, which
    /// watches the settings for the editor (and stops when it closes), so controllers needn't subscribe to them.
    /// </summary>
    public event Action? FeaturesChanged;

    public void RaiseFeaturesChanged() => FeaturesChanged?.Invoke();

    public void Detach()
    {
        Detaching?.Invoke(Active);
        _hooked?.Changed -= OnDocumentChanged;
        _hooked = null;

        Active = null;
    }

    public void Attach(OpenDocument? doc)
    {
        Active = doc;
        _hooked = doc?.Document;
        _hooked?.Changed += OnDocumentChanged;

        Attached?.Invoke(doc);
    }

    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (Active is { } doc)
            TextChanged?.Invoke(doc);
    }
}
