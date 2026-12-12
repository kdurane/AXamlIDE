using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AXamlIDE.Models;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Git;
using CommunityToolkit.Mvvm.Input;
using AXamlIDE.Shell;

namespace AXamlIDE.ViewModels;

/// <summary>
/// A document tab showing one changed file side by side (Views/DiffView), as git sees it:
///
///   unstaged changes   staged version (or HEAD)  vs  the file on disk
///   staged changes     HEAD                      vs  the staged version
///   a commit's change  its parent                vs  the commit (from the Git graph)
///
/// The unstaged changes' right side is the file itself, and can be edited, as in Visual Studio and VS Code: it's
/// the open file's own text (<see cref="RightDocument"/> is its TextDocument, so both show every edit, and share
/// undo and the unsaved marker). When the file isn't open, it's the text on disk until the first edit, which opens
/// the file with that text (DocumentManager.Adopt: it gets a tab, in the background), so Save, the unsaved marker and
/// closing work as for any open file. The diff is worked out again a moment after the text stops changing.
///
/// It re-reads the sides when the Git status changes in a way that touches this file, so saving, staging or
/// committing updates it (a commit's change never changes, so that's read once).
/// Opening the same file's diff again (same side or commit) brings this tab back instead of making another.
/// </summary>
public sealed class DiffDockable : PageDockable
{
    private static readonly TimeSpan RediffDelay = TimeSpan.FromMilliseconds(300);

    private readonly GitService _git;
    private readonly GitStatusTracker? _tracker;   // null for a commit's change
    private readonly IDocumentHost _documents;
    private readonly string _repositoryRoot;
    private readonly string _relativePath;
    private readonly string? _originalRelativePath;
    private readonly string? _commit;   // a commit's change: the commit, and its first parent (null for the first commit)
    private readonly string? _parent;
    private readonly bool _isWorkingTree;   // the unstaged changes: the right side is the file
    private readonly DispatcherTimer _rediffTimer;
    private readonly string _baseTitle;
    private int _loadVersion;
    private int _diffVersion;
    private Sources? _loaded;   // what the shown diff was read from
    private OpenDocument? _edited;   // the open file RightDocument belongs to; null while it's our copy of the disk's text
    private Encoding _diskEncoding = new UTF8Encoding(false);
    private bool _fileExists;
    private bool _settingText;   // RightDocument changing because we read the disk, not because the user typed

    /// <summary>
    /// Everything that decides what the two sides contain: the HEAD commit (a clean file's text), the file's own
    /// HEAD and staged object names (when it has changes), and for the unstaged side the file on disk. When none of
    /// it moved, a reload would read the same text again.
    /// </summary>
    private sealed record Sources(string? HeadCommit, string? HeadObject, string? IndexObject, DateTime DiskWriteUtc, long DiskLength);

    public DiffDockable(GitChangeItem item, string repositoryRoot, GitService git, GitStatusTracker tracker, IDocumentHost documents)
        : this(git, documents, repositoryRoot, item.Change.RelativePath, item.Change.OriginalRelativePath, item.Change.FullPath,
            $"{item.FileName} ({(item.IsStagedSide ? "staged" : "changes")})")
    {
        _tracker = tracker;
        IsStagedSide = item.IsStagedSide;
        _isWorkingTree = !item.IsStagedSide;
        Id = IdFor(item);
        LeftTitle = IsStagedSide ? "HEAD" : "Staged / HEAD";
        RightTitle = IsStagedSide ? "Staged" : "Working tree";

        if (_isWorkingTree)
        {
            if (documents.Find(FilePath) is { } open)
                UseOpenDocument(open);
            documents.Opened += OnFileOpened;
            documents.Closed += OnFileClosed;
        }
        tracker.Changed += OnStatusChanged;
        if (!Avalonia.Controls.Design.IsDesignMode)   // the designer's sample (SampleData/DesignData) calls ShowSample instead
            ReloadAsync().Forget();
    }

    /// <summary>What <paramref name="commit"/> changed in <paramref name="file"/> (a file under a commit in the Git graph).</summary>
    public DiffDockable(GitCommit commit, GitCommitFile file, string repositoryRoot, GitService git, IDocumentHost documents)
        : this(git, documents, repositoryRoot, file.RelativePath, file.OriginalRelativePath,
            GitStatus.ToFullPath(repositoryRoot, file.RelativePath), $"{Path.GetFileName(file.RelativePath)} ({commit.ShortHash})")
    {
        _commit = commit.Hash;
        _parent = commit.Parents.Count > 0 ? commit.Parents[0] : null;
        Id = $"diff:{commit.Hash}:{FilePath}";
        LeftTitle = _parent is null ? "(no parent)" : _parent[..Math.Min(7, _parent.Length)];
        RightTitle = commit.ShortHash;
        ReloadAsync().Forget();
    }

    private DiffDockable(GitService git, IDocumentHost documents, string repositoryRoot, string relativePath,
        string? originalRelativePath, string filePath, string title)
    {
        _git = git;
        _documents = documents;
        _repositoryRoot = repositoryRoot;
        _relativePath = relativePath;
        _originalRelativePath = originalRelativePath;
        FilePath = filePath;
        _baseTitle = title;
        Title = title;
        CanPin = false;
        LeftTitle = RightTitle = "";

        RightDocument = new TextDocument();   // the setter listens to it
        _rediffTimer = new DispatcherTimer { Interval = RediffDelay };
        _rediffTimer.Tick += (_, _) =>
        {
            _rediffTimer.Stop();
            RediffAsync().Forget();
        };
        OpenFileCommand = new RelayCommand(OpenFile, () => File.Exists(FilePath));
    }

    /// <summary>The tab id for an item's diff (one tab per file and side).</summary>
    public static string IdFor(GitChangeItem item) => $"diff:{(item.IsStagedSide ? "staged" : "changes")}:{item.Change.FullPath}";

    public string FilePath { get; }
    public bool IsStagedSide { get; }
    public string LeftTitle { get; }
    public string RightTitle { get; }

    /// <summary>The old version's text.</summary>
    public string LeftText
    {
        get;
        private set => SetProperty(ref field, value);
    } = "";

    /// <summary>
    /// The new version's text: the open file's own document for the unstaged changes (see the class summary),
    /// else ours. Raises PropertyChanged when it's swapped for another (the file opened or closed).
    /// </summary>
    public TextDocument RightDocument
    {
        get;
        private set
        {
            if (ReferenceEquals(field, value))
                return;
            if (field is not null)
            {
                field.Changing -= OnRightChanging;
                field.Changed -= OnRightChanged;
            }
            field = value;
            field.Changing += OnRightChanging;
            field.Changed += OnRightChanged;
            OnPropertyChanged();
        }
    }

    /// <summary>Whether the right side can be edited: the unstaged changes of a text file that's on disk.</summary>
    public bool CanEditRight
    {
        get;
        private set => SetProperty(ref field, value);
    }

    public override OpenDocument? EditedDocument => _edited;

    /// <summary>The two sides, lined up; null until loaded.</summary>
    public SideBySideDiff? Diff
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
                OnPropertyChanged(nameof(Summary));
        }
    }

    public string Summary => Diff switch
    {
        null => "Loading...",
        { IsBinary: true } => "Binary file",
        { ChangeCount: 0 } => "No changes",
        { ChangeCount: 1 } => "1 change",
        var diff => $"{diff.ChangeCount} changes"
    };

    public RelayCommand OpenFileCommand { get; }

    /// <summary>For the designer's sample (SampleData/DesignData): these texts, without git or the disk.</summary>
    internal void ShowSample(string left, string right)
    {
        LeftText = left;
        SetRightText(right);
        Diff = SideBySideDiff.Compare(left, right);
    }

    private void OpenFile()
    {
        try
        {
            _documents.OpenAndActivate(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // gone or unreadable since the button was enabled; the next reload disables it
        }
    }

    // ------------------------------------------------------------- the right side's document

    private void UseOpenDocument(OpenDocument document)
    {
        if (_edited is not null)
            _edited.PropertyChanged -= OnEditedPropertyChanged;
        _edited = document;
        document.PropertyChanged += OnEditedPropertyChanged;
        RightDocument = document.Document;
        CanEditRight = !document.IsReadOnly;
        OnPropertyChanged(nameof(EditedDocument));
        UpdateTitle();
    }

    private void OnEditedPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OpenDocument.IsDirty))
            UpdateTitle();
    }

    /// <summary>The unsaved marker, as the file's own tab shows it.</summary>
    private void UpdateTitle() => Title = _edited is { IsDirty: true } ? _baseTitle + " •" : _baseTitle;

    /// <summary>The file was opened (from the explorer, or by our own first edit): show its document from now on.</summary>
    private void OnFileOpened(OpenDocument document)
    {
        if (_edited is null && GitStatus.PathComparer.Equals(document.Path, FilePath))
            UseOpenDocument(document);   // our copy held the disk's text, as the new document does, so nothing is lost
    }

    /// <summary>Its tab was closed (saved, or its changes thrown away): back to our own copy of what's on disk.</summary>
    private void OnFileClosed(OpenDocument document)
    {
        if (!ReferenceEquals(document, _edited))
            return;
        document.PropertyChanged -= OnEditedPropertyChanged;
        _edited = null;
        RightDocument = new TextDocument();
        OnPropertyChanged(nameof(EditedDocument));
        UpdateTitle();
        ReloadAsync().Forget();
    }

    /// <summary>The first edit to our copy of the disk's text: make it the file's own document (before the edit lands).</summary>
    private void OnRightChanging(object? sender, DocumentChangeEventArgs e)
    {
        if (_settingText || _edited is not null || !CanEditRight || !_isWorkingTree)
            return;
        var document = _documents.Adopt(FilePath, RightDocument, _diskEncoding);   // raises Opened: OnFileOpened takes it
        if (_edited is null)
            UseOpenDocument(document);
    }

    private void OnRightChanged(object? sender, EventArgs e)
    {
        if (_settingText)
            return;
        _rediffTimer.Stop();
        _rediffTimer.Start();
    }

    /// <summary>Our own copy's text (read from git or the disk), with no undo back past it.</summary>
    private void SetRightText(string text)
    {
        if (_edited is not null || RightDocument.Text == text)
            return;
        _settingText = true;
        try
        {
            RightDocument.Text = text;
            RightDocument.UndoStack.ClearAll();
        }
        finally
        {
            _settingText = false;
        }
    }

    // ------------------------------------------------------------- reading the sides

    /// <summary>
    /// The status changes whenever any file in the repository does (every save anywhere), and a reload costs two git
    /// processes plus a diff, for each open diff tab. So only reload when something this tab shows has changed.
    /// </summary>
    private async void OnStatusChanged()
    {
        if (CurrentSources() is { } now && now == _loaded)
            return;
        await ReloadAsync();
    }

    /// <summary>What the sides would be read from now; null when that can't be told (then always reload).</summary>
    private Sources? CurrentSources()
    {
        if (_tracker?.Current is not { } status)
            return null;
        var change = status.ChangeFor(FilePath);
        if (change is not null && (change.HeadObject is null || change.IndexObject is null))
            return null;   // untracked or conflicted: git gives no object names to compare
        var disk = IsStagedSide ? null : new FileInfo(FilePath);
        return new Sources(status.HeadCommit, change?.HeadObject, change?.IndexObject,
            disk is { Exists: true } ? disk.LastWriteTimeUtc : default,
            disk is { Exists: true } ? disk.Length : -1);
    }

    private async Task ReloadAsync()
    {
        var version = ++_loadVersion;
        var sources = CurrentSources();   // taken before reading, so a change made while reading still reloads
        string left;
        string? right;   // null: the right side is the open file, as it is
        if (_commit is not null)
        {
            left = _parent is null ? "" : await _git.ReadAtCommitAsync(_repositoryRoot, _parent, _originalRelativePath ?? _relativePath) ?? "";
            right = await _git.ReadAtCommitAsync(_repositoryRoot, _commit, _relativePath) ?? "";   // "" when it deleted the file
        }
        else if (IsStagedSide)
        {
            left = await _git.ReadCommittedAsync(_repositoryRoot, _originalRelativePath ?? _relativePath) ?? "";
            right = await _git.ReadStagedAsync(_repositoryRoot, _relativePath) ?? "";
        }
        else
        {
            left = await _git.ReadStagedAsync(_repositoryRoot, _relativePath)
                   ?? await _git.ReadCommittedAsync(_repositoryRoot, _relativePath)
                   ?? "";
            right = _edited is null ? await ReadDiskAsync() : null;
        }
        if (version != _loadVersion)
            return;   // a newer reload started meanwhile

        LeftText = left;
        if (right is not null)
        {
            SetRightText(right);
            CanEditRight = _isWorkingTree && _fileExists && !right.Contains('\0');
        }
        _loaded = sources;
        OpenFileCommand.NotifyCanExecuteChanged();
        await RediffAsync();
    }

    /// <summary>Compare the left text with the right side as it is now (off the UI thread); the newest call wins.</summary>
    private async Task RediffAsync()
    {
        var version = ++_diffVersion;
        var left = LeftText;
        var right = RightDocument.Text;
        var diff = await Task.Run(() => SideBySideDiff.Compare(left, right));
        if (version == _diffVersion)
            Diff = diff;
    }

    private async Task<string> ReadDiskAsync()
    {
        try
        {
            _fileExists = File.Exists(FilePath);
            if (!_fileExists)
                return "";
            var (text, encoding) = FileEncodings.Read(await File.ReadAllBytesAsync(FilePath));
            _diskEncoding = encoding;
            return text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _fileExists = false;
            return "";
        }
    }

    /// <summary>The first row of the next (or previous) block of changes after row <paramref name="row"/>, or null.</summary>
    public int? NextChange(int row, bool forward)
    {
        if (Diff is not { } diff)
            return null;
        var starts = diff.ChangeStarts().ToList();
        return forward
            ? starts.Cast<int?>().FirstOrDefault(start => start > row) ?? starts.Cast<int?>().FirstOrDefault()
            : starts.Cast<int?>().LastOrDefault(start => start < row) ?? starts.Cast<int?>().LastOrDefault();
    }

    public override void Dispose()
    {
        _rediffTimer.Stop();
        if (_tracker is not null)
            _tracker.Changed -= OnStatusChanged;
        if (_isWorkingTree)
        {
            _documents.Opened -= OnFileOpened;
            _documents.Closed -= OnFileClosed;
        }
        if (_edited is not null)
            _edited.PropertyChanged -= OnEditedPropertyChanged;
        RightDocument.Changing -= OnRightChanging;
        RightDocument.Changed -= OnRightChanged;
    }
}
