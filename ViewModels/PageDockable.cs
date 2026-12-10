using System;
using Dock.Model.Mvvm.Controls;

namespace AXamlIDE.ViewModels;

/// <summary>
/// A document tab that isn't a file: a diff (DiffDockable), the NuGet manager (NuGetDockable), a project's Publish
/// page (PublishDockable)... There's one tab per <see cref="Dock.Model.Core.IDockable.Id"/>: opening the same page again brings the open tab back
/// (DockLayoutViewModel.OpenPage). Disposed when its tab is closed; its view comes from Views/DockViewCache.
/// </summary>
public abstract class PageDockable : Document, IDisposable
{
    /// <summary>
    /// The tab the user is in (set by DockLayoutViewModel), so its view takes the Edit menu's actions and keys
    /// (Ctrl+F...) that an editor tab would.
    /// </summary>
    public bool IsCurrent
    {
        get;
        internal set => SetProperty(ref field, value);
    }

    /// <summary>
    /// The file this page edits, if any (a diff's right side once it's the file's own text): File > Save saves it
    /// while the page is in front. Raises PropertyChanged when it changes.
    /// </summary>
    public virtual Models.OpenDocument? EditedDocument => null;

    public abstract void Dispose();
}
