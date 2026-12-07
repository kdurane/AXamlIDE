namespace AXamlIDE.Models;

/// <summary>
/// A branch for the branch picker (the status bar's, as Visual Studio's): what it is, and enough about its last
/// commit to recognise it.
/// </summary>
/// <param name="Name">The short name: "main", or "origin/main" for a remote one.</param>
/// <param name="WorktreePath">The folder of another worktree that has it checked out (git won't check it out
/// twice), or null.</param>
/// <param name="Upstream">The remote branch a local one tracks ("origin/main"), or null.</param>
/// <param name="Track">How far it is from its upstream, as git puts it ("ahead 1, behind 2"), or "".</param>
/// <param name="When">When its last commit was made, as git puts it ("3 days ago").</param>
/// <param name="Subject">Its last commit's subject line.</param>
public sealed record GitBranch(
    string Name,
    bool IsRemote,
    bool IsCurrent,
    string? WorktreePath,
    string? Upstream,
    string Track,
    string When,
    string Subject)
{
    /// <summary>The name without the remote: "feature" for "origin/feature" (the local branch it would make).</summary>
    public string LocalName => IsRemote && Name.IndexOf('/') is var slash and > 0 ? Name[(slash + 1)..] : Name;
}
