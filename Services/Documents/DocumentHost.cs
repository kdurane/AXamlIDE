using System;
using System.Text;
using AvaloniaEdit.Document;
using System.Collections.Generic;
using System.Threading.Tasks;
using AXamlIDE.Models;
using AXamlIDE.Services.Search;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Services.Documents;

/// <summary>
/// The app's <see cref="IDocumentHost"/>: opening a file adds it to <see cref="DocumentManager"/>, and
/// activating it sets <see cref="DocumentManager.Active"/>, which every tab strip follows.
/// </summary>
public sealed class DocumentHost(DocumentManager documents, WorkspaceModel workspace) : IDocumentHost
{
    private readonly WorkspaceSearchService _search = new();

    public OpenDocument? Active => documents.Active;

    public OpenDocument Open(string path) => documents.Open(path);

    public OpenDocument? Find(string path) => documents.Find(path);

    public OpenDocument OpenReadOnly(string path, string text, string languageId)
        => documents.OpenReadOnly(path, text, languageId);

    public OpenDocument Adopt(string path, TextDocument document, Encoding encoding) => documents.Adopt(path, document, encoding);

    public event Action<OpenDocument>? Opened
    {
        add => documents.Opened += value;
        remove => documents.Opened -= value;
    }

    public event Action<OpenDocument>? Closed
    {
        add => documents.Closed += value;
        remove => documents.Closed -= value;
    }

    public event Action<OpenDocument>? Saved
    {
        add => documents.Saved += value;
        remove => documents.Saved -= value;
    }

    public void Activate(OpenDocument document) => documents.BringToFront(document);

    public async Task<IReadOnlyList<string>> GetWorkspaceFilesAsync()
        => workspace.SearchRoots is { Count: > 0 } roots ? await _search.ListWorkspaceFilesAsync(roots) : [];
}
