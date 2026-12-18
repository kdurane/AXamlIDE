using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Settings;
using AXamlIDE.Shell;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.Services.Preview;

/// <summary>
/// XAML hot reload (VS's XAML Hot Reload for WPF), our own: when an .axaml file is saved while its app runs from the
/// IDE (Run or Debug), its text goes to the hook in the app (<see cref="LiveTreeService"/>), which fills the controls
/// on screen built from it in again from the new XAML (Projects/AXamlIDE.PreviewHook/HotReload.cs). Debug &gt; Apply
/// XAML Changes (Alt+F10) sends the active file without saving. What happened goes to the status bar. Off with
/// Features.XamlHotReload.
/// </summary>
public sealed class XamlHotReloadService
{
    // The app's first reload loads Avalonia's XAML compiler (a few seconds); one paused in the debugger answers when it
    // goes on, so this is generous.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly LiveTreeService _live;
    private readonly IEditorSettings _settings;
    private readonly IMessenger _messenger;
    private readonly Dictionary<string, string?> _beforeSave = new(StringComparer.Ordinal);

    public XamlHotReloadService(DocumentManager documents, LiveTreeService live, IEditorSettings settings, IMessenger messenger)
    {
        _live = live;
        _settings = settings;
        _messenger = messenger;
        // The file as it was before the save: what the app has now, so the hook knows what the old XAML set on the
        // control (an attribute taken out goes back to its default).
        documents.Saving += document =>
        {
            if (IsXaml(document) && _live.IsRunning && _settings.Features.XamlHotReload)
                _beforeSave[document.Path] = ReadDisk(document.Path);
        };
        documents.Saved += document =>
        {
            if (IsXaml(document) && _live.IsRunning && _settings.Features.XamlHotReload)
                ApplyAsync(document).Forget();
        };
    }

    public static bool IsXaml(OpenDocument? document)
        => document is not null && Path.GetExtension(document.Path).Equals(".axaml", StringComparison.OrdinalIgnoreCase);

    /// <summary>Sends the document's text (saved or not) to the running app.</summary>
    public async Task ApplyAsync(OpenDocument document)
    {
        if (!_settings.Features.XamlHotReload)
        {
            Status("XAML Hot Reload is off (Settings > Environment).");
            return;
        }
        if (!_live.IsRunning)
        {
            Status("XAML Hot Reload: start the app first (Run or Debug).");
            return;
        }
        // Saving: the text before the save. Alt+F10: what's on disk (it may be what the app was built from).
        var before = _beforeSave.Remove(document.Path, out var saved) ? saved : ReadDisk(document.Path);
        var request = XamlHotReloadProtocol.Request(document.Path, document.Document.Text, before);
        var answer = await _live.RequestAsync(request, Timeout);
        Status(XamlHotReloadProtocol.Describe(document.Title, answer));
    }

    private static string? ReadDisk(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Status(string text) => _messenger.Send(new StatusMessage(text));
}
