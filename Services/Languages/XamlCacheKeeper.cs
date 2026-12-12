using AXamlIDE.Messages;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Xaml;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.Services.Languages;

/// <summary>
/// Tells the XAML language service when what it remembers about a project goes out of date, so completion can trust
/// its caches between changes instead of walking the project's folders on every keystroke to check them:
///   - a build finished: the project's DLL may have been rebuilt somewhere else (another configuration);
///   - an .axaml file was saved here, or changed on disk (heard from the workspace's watcher): its x:Keys and style
///     classes may have changed.
/// A change the watcher can't see (outside the workspace) is picked up by the completion service's own periodic recheck.
/// </summary>
public sealed class XamlCacheKeeper
{
    public XamlCacheKeeper(XamlLanguageService xaml, DocumentManager documents, WorkspaceFileWatcher disk, IMessenger messenger)
    {
        messenger.Register<XamlCacheKeeper, BuildFinishedMessage>(this, (_, _) => xaml.OnBuildFinished());
        documents.Saved += document => xaml.OnFileChanged(document.Path);
        disk.FileChanged += xaml.OnFileChanged;
    }
}
