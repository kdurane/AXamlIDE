using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using AvaloniaEdit.Document;
using AXamlIDE.Models;

namespace AXamlIDE.Services.Documents;

/// <summary>
/// Opens files and brings their tab to the front, so the editor can open documents without
/// knowing about tabs, docks or windows. Implemented by <see cref="DocumentHost"/>.
/// </summary>
public interface IDocumentHost
{
    /// <summary>The selected tab, in whichever window it is (null when no tab is open).</summary>
    OpenDocument? Active { get; }

    OpenDocument Open(string path);
    /// <summary>The document open at <paramref name="path"/>, or null when it isn't open (nothing is opened).</summary>
    OpenDocument? Find(string path);
    OpenDocument OpenReadOnly(string path, string text, string languageId);

    /// <summary>Open the file with <paramref name="document"/>, which holds what's on disk, as its text (DocumentManager.Adopt).</summary>
    OpenDocument Adopt(string path, TextDocument document, Encoding encoding);

    /// <summary>A file was opened (it has a tab now).</summary>
    event Action<OpenDocument>? Opened;

    /// <summary>A file was closed (its tab is gone).</summary>
    event Action<OpenDocument>? Closed;

    /// <summary>A file was saved.</summary>
    event Action<OpenDocument>? Saved;
    void Activate(OpenDocument document);
    Task<IReadOnlyList<string>> GetWorkspaceFilesAsync();
}

public static class DocumentHostExtensions
{
    /// <summary>Open the file (or find it if already open) and make it the active tab.</summary>
    public static OpenDocument OpenAndActivate(this IDocumentHost host, string path)
    {
        var document = host.Open(path);
        host.Activate(document);
        return document;
    }
}
