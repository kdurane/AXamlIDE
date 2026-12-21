using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using AvaloniaEdit.Document;
using AXamlIDE.Models;
using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Services.Documents;

/// <summary>
/// Single source of truth for open files. The LSP layer subscribes to the events
/// and never touches the tab strip directly.
/// </summary>
public sealed class DocumentManager
{
    // Windows and macOS paths are case-insensitive: "c:src.cs" and "C:src.cs" are one open document.
    private readonly Dictionary<string, OpenDocument> _byPath = [with(GitStatus.PathComparer)];

    public ObservableCollection<OpenDocument> Documents { get; } = [];

    public event Action<OpenDocument>? Opened;    // -> didOpen + create DocumentSync
    public event Action<OpenDocument>? Closing;   // -> didClose
    public event Action<OpenDocument>? Closed;    // gone from Documents (a diff showing it goes back to the disk's text)
    public event Action<OpenDocument>? Saving;    // -> flush pending didChange
    public event Action<OpenDocument>? Saved;     // -> didSave

    /// <summary>Raised when the active (front) tab changes; the argument is null when no tab is open.</summary>
    public event Action<OpenDocument?>? ActiveChanged;

    /// <summary>
    /// <see cref="BringToFront"/> on the document that's already <see cref="Active"/>: its tab should come to the
    /// front anyway (a page tab, like a diff or a debugger visualizer, may be in front of it).
    /// </summary>
    public event Action<OpenDocument>? FrontRequested;

    /// <summary>Make the document the active one and show its tab, even if it already was (navigation does this).</summary>
    public void BringToFront(OpenDocument document)
    {
        if (ReferenceEquals(Active, document))
            FrontRequested?.Invoke(document);
        else
            Active = document;
    }

    /// <summary>
    /// The document in the front tab, or null. Set by the shell on tab change. Its CaretOffset is
    /// kept current by the editor, so other areas can ask "where is the user?" without the editor.
    /// </summary>
    public OpenDocument? Active
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            ActiveChanged?.Invoke(value);
        }
    }

    public OpenDocument Open(string path)
    {
        if (_byPath.TryGetValue(path, out var existing))
            return existing;                       // already open: just activate it

        // In the encoding it's in (a BOM, else UTF-8, else Windows-1252: FileEncodings), so saving writes it back the same.
        var (text, encoding) = FileEncodings.Read(File.ReadAllBytes(path));
        // Code the debugger decompiled can't be changed (DecompiledSources).
        var doc = new OpenDocument(path, text, encoding, LanguageFor(path),
            isReadOnly: Services.Debugging.DecompiledSources.IsInside(path));

        _byPath[path] = doc;
        Documents.Add(doc);
        Opened?.Invoke(doc);
        return doc;
    }

    /// <summary>
    /// Open the file with <paramref name="document"/> as its text: one that already holds what's on disk, so it
    /// becomes the file's own (a diff's right side, edited before the file had a tab). The file's already open: that one.
    /// </summary>
    public OpenDocument Adopt(string path, TextDocument document, Encoding encoding)
    {
        if (_byPath.TryGetValue(path, out var existing))
            return existing;

        var doc = new OpenDocument(path, document, encoding, LanguageFor(path));
        _byPath[path] = doc;
        Documents.Add(doc);
        Opened?.Invoke(doc);
        return doc;
    }

    /// <summary>
    /// The file a page tab edits while it's in front and no file tab is <see cref="Active"/> (a diff's right side):
    /// what Save saves then. Set by the shell.
    /// </summary>
    public OpenDocument? PageDocument { get; set; }

    public OpenDocument OpenReadOnly(string path, string text, string languageId)
    {
        if (_byPath.TryGetValue(path, out var existing))
            return existing;

        var doc = new OpenDocument(path, text, Encoding.UTF8, languageId, isReadOnly: true);
        _byPath[path] = doc;
        Documents.Add(doc);
        Opened?.Invoke(doc);
        return doc;
    }

    /// <summary>Returns false if the document is dirty and <paramref name="force"/> is not set.</summary>
    public bool Close(OpenDocument doc, bool force = false)
    {
        if (doc.IsDirty && !force) return false;

        Closing?.Invoke(doc);
        _byPath.Remove(doc.Path);
        Documents.Remove(doc);
        if (ReferenceEquals(Active, doc))
            Active = null;
        Closed?.Invoke(doc);
        return true;
    }

    public void Save(OpenDocument doc)
    {
        if (doc.IsReadOnly)
            throw new InvalidOperationException("This document is read-only.");

        Saving?.Invoke(doc);  // e.g. flush pending edits to the language server first
        doc.Save();
        Saved?.Invoke(doc);
    }

    /// <summary>The document open at <paramref name="path"/>, or null.</summary>
    public OpenDocument? Find(string path) => _byPath.GetValueOrDefault(path);

    /// <summary>The open document a server URI names, however the server spelled it (see FileUris).</summary>
    public OpenDocument? ByUri(string uri)
        => Documents.FirstOrDefault(d => d.Uri == uri) ?? (FileUris.ToPath(uri) is { } path ? _byPath.GetValueOrDefault(path) : null);

    private static string LanguageFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".axaml" or ".xaml" => LanguageIds.Axaml,
        ".cs" => LanguageIds.CSharp,
        ".csproj" or ".props" or ".targets" or ".manifest" => LanguageIds.Xml,
        ".json" => LanguageIds.Json,
        _ => LanguageIds.PlainText
    };
}
