using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>A row in the branch picker: a section heading, a branch, or "create a branch named what you typed".</summary>
public abstract record BranchPickerRow
{
    /// <summary>Headings can't be picked (or selected with the arrow keys).</summary>
    public virtual bool IsPickable => true;
}

public sealed record BranchHeadingRow(string Text) : BranchPickerRow
{
    public override bool IsPickable => false;
}

public sealed record BranchRow(GitBranch Branch) : BranchPickerRow
{
    /// <summary>"↑1 ↓2" from git's "ahead 1, behind 2"; "gone" when its upstream was deleted.</summary>
    public string TrackText => Branch.Track.Replace("ahead ", "↑").Replace("behind ", "↓").Replace(",", "");

    public bool InOtherWorktree => Branch.WorktreePath is not null;

    public string ToolTip => string.Join("\n", new[]
    {
        Branch.Name + (Branch.Upstream is { } upstream ? $" (tracks {upstream})" : ""),
        $"{Branch.When}: {Branch.Subject}",
        Branch.WorktreePath is { } worktree ? $"Checked out in the worktree at {worktree}" : null
    }.Where(line => line is not null));
}

public sealed record CreateBranchRow(string Name) : BranchPickerRow
{
    public string Text => $"Create branch '{Name}' and switch to it";
}

/// <summary>
/// The status bar's branch picker, as Visual Studio's: click the branch (or Git > Branch > Switch Branch) for a
/// filterable list of local and remote branches, the current one ticked, ones in another worktree marked. Enter or
/// a click switches; typing a name no branch has offers to create it. When local changes are in the way, it asks
/// whether to stash or discard them rather than just failing.
/// </summary>
public sealed partial class GitViewModel
{
    private IReadOnlyList<GitBranch> _pickerBranches = [];

    /// <summary>Raised to open the picker (MainWindow shows it on the status bar's branch).</summary>
    public event Action? BranchPickerRequested;

    /// <summary>Raised when a row was chosen, so the picker closes before anything slow (or a dialog) happens.</summary>
    public event Action? BranchPickerCloseRequested;

    public ObservableCollection<BranchPickerRow> BranchRows { get; } = [];

    [ObservableProperty]
    private BranchPickerRow? _selectedBranchRow;

    [ObservableProperty]
    private string _branchFilter = "";

    [ObservableProperty]
    private bool _isLoadingBranches;

    partial void OnBranchFilterChanged(string value) => FillBranchRows();

    /// <summary>Read the branches afresh (the picker calls this each time it opens).</summary>
    public async Task LoadBranchPickerAsync()
    {
        BranchFilter = "";
        if (_tracker.RepositoryRoot is not { } root)
            return;
        IsLoadingBranches = true;
        try
        {
            _pickerBranches = await _git.GetBranchDetailsAsync(root);
        }
        catch (Services.Git.GitException ex)
        {
            _pickerBranches = [];
            Report(ex.Message);
        }
        finally
        {
            IsLoadingBranches = false;
        }
        FillBranchRows();
    }

    /// <summary>Sample branches for the designer preview (SampleData).</summary>
    internal void ShowBranchesForDesign(IReadOnlyList<GitBranch> branches)
    {
        _pickerBranches = branches;
        FillBranchRows();
    }

    private void FillBranchRows()
    {
        var filter = BranchFilter.Trim();
        bool Matches(GitBranch branch) => filter.Length == 0 || branch.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);

        BranchRows.Clear();
        if (filter.Length > 0 && !filter.Contains(' ') && _pickerBranches.All(branch => branch.Name != filter && branch.LocalName != filter))
            BranchRows.Add(new CreateBranchRow(filter));
        AddSection("Local branches", _pickerBranches.Where(branch => !branch.IsRemote && Matches(branch)));
        AddSection("Remote branches", _pickerBranches.Where(branch => branch.IsRemote && Matches(branch)));

        // With nothing typed, the branch you were on before (Enter goes back to it). Else the best matching branch
        // (one starting with the text, then any), so Enter never creates a branch while one matches; Up reaches
        // "Create branch" at the top.
        var branchRows = BranchRows.OfType<BranchRow>().ToList();
        SelectedBranchRow = filter.Length == 0
            ? branchRows.FirstOrDefault(row => !row.Branch.IsCurrent) ?? branchRows.FirstOrDefault()
            : branchRows.FirstOrDefault(row => row.Branch.Name.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
              ?? branchRows.FirstOrDefault(row => row.Branch.LocalName.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
              ?? branchRows.FirstOrDefault()
              ?? BranchRows.FirstOrDefault(row => row.IsPickable);

        void AddSection(string heading, IEnumerable<GitBranch> branches)
        {
            var rows = branches.Select(branch => new BranchRow(branch)).ToList();
            if (rows.Count == 0)
                return;
            BranchRows.Add(new BranchHeadingRow(heading));
            foreach (var row in rows)
                BranchRows.Add(row);
        }
    }

    /// <summary>Up/Down from the filter box: the next pickable row that way.</summary>
    public void MoveBranchSelection(int step)
    {
        var index = SelectedBranchRow is { } selected ? BranchRows.IndexOf(selected) : -1;
        for (var i = index + step; i >= 0 && i < BranchRows.Count; i += step)
            if (BranchRows[i].IsPickable)
            {
                SelectedBranchRow = BranchRows[i];
                return;
            }
    }

    [RelayCommand]
    private Task ChooseBranchRow(BranchPickerRow? row)
    {
        row ??= SelectedBranchRow;
        if (row is null || !row.IsPickable)
            return Task.CompletedTask;
        BranchPickerCloseRequested?.Invoke();
        return row switch
        {
            CreateBranchRow create => RunAsync(root => _git.CreateBranchAsync(root, create.Name), null,
                $"Switched to the new branch {create.Name}."),
            BranchRow { Branch.IsCurrent: true } => Task.CompletedTask,
            BranchRow branch => SwitchToAsync(branch.Branch),
            _ => Task.CompletedTask
        };
    }

    /// <summary>
    /// Switch to a branch. A remote one switches to the local branch of the same name if there is one, else makes a
    /// local branch that tracks it. One checked out in another worktree offers to open that folder instead.
    /// </summary>
    private async Task SwitchToAsync(GitBranch branch)
    {
        if (branch.IsRemote && _pickerBranches.FirstOrDefault(local => !local.IsRemote && local.Name == branch.LocalName) is { } local)
            branch = local;
        if (branch.IsCurrent)
            return;
        if (branch.WorktreePath is { } worktree)
        {
            if (await _dialogs.ChooseAsync("Switch Branch",
                    $"'{branch.Name}' is checked out in another worktree, at {worktree}. Git won't check a branch out in two " +
                    "places at once. Open that folder instead?", ["Open Folder"]) is not null)
                _messenger.Send(new OpenWorkspaceMessage(worktree));
            return;
        }

        var target = branch.Name;
        var done = $"Switched to {branch.LocalName}.";
        var error = await TryRunAsync(root => _git.SwitchBranchAsync(root, target), null, done);
        if (error is not { Length: > 0 })
            return;

        // Changed files the other branch would overwrite: offer to stash or discard them (Visual Studio's choice).
        var blocking = FilesInTheWay(error);
        if (blocking.Count == 0)
        {
            Report(error);
            return;
        }
        const string stash = "Stash and Switch", discard = "Discard and Switch";
        var choice = await _dialogs.WarnAsync("Switch Branch",
            $"Switching to '{branch.LocalName}' would overwrite your changes to these files. Stash all your changes (put " +
            "aside, to pop later from Git's ... > Stash), or discard the changes to just these files?", [stash, discard], blocking);
        if (choice == stash)
            await RunAsync(async root =>
            {
                await _git.StashAsync(root, $"Before switching to {branch.LocalName}");
                await _git.SwitchBranchAsync(root, target);
            }, null, done + " Your changes are in the stash.");
        else if (choice == discard)
            await RunAsync(async root =>
            {
                await _git.DiscardFilesAsync(root, blocking);
                await _git.SwitchBranchAsync(root, target);
            }, null, done);
    }

    /// <summary>
    /// The files from git's "Your local changes to the following files would be overwritten by checkout:" (one per
    /// line, tab-indented), or none for any other error.
    /// </summary>
    private static List<string> FilesInTheWay(string error)
    {
        if (!error.Contains("local changes to the following files would be overwritten", StringComparison.Ordinal))
            return [];
        return error.Split('\n')
            .SkipWhile(line => !line.Contains("would be overwritten", StringComparison.Ordinal))
            .Skip(1)
            .TakeWhile(line => line.StartsWith('\t'))
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();
    }
}
