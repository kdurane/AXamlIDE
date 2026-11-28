using System.Collections.Generic;

// The messages between AXamlIDE and its MSBuild host: one JSON line each way per request.
// This file is compiled into both the host and AXamlIDE.Core (linked in its .csproj), so the two can't drift.
namespace AXamlIDE.MsBuildHost;

internal static class HostCommands
{
    /// <summary>Evaluate a project: its files, references and a few properties. The default.</summary>
    public const string Evaluate = "evaluate";

    /// <summary>One file's build action (item type) and metadata in a project.</summary>
    public const string GetItem = "getItem";

    /// <summary>Change one file's build action and/or one metadata value, write the project, and return the result.</summary>
    public const string SetItem = "setItem";

    /// <summary>A file or folder was moved, renamed or deleted: fix the paths the project file names it by.</summary>
    public const string MoveItem = "moveItem";
}

/// <param name="Command">One of <see cref="HostCommands"/>; null means Evaluate.</param>
/// <param name="ItemType">SetItem: the new build action, or null to keep it.</param>
/// <param name="NewPath">MoveItem: where the file or folder (<paramref name="FilePath"/>) went, or null if it was deleted.</param>
/// <param name="MetadataName">SetItem: the metadata to change, or null; an empty <paramref name="MetadataValue"/> clears it.</param>
/// <param name="Configuration">Evaluate: the build configuration ("Debug", "Release"), so OutputPath matches what
/// <c>dotnet build -c</c> writes; null means the project's default.</param>
internal sealed record HostRequest(
    string ProjectPath,
    string? Command = null,
    string? FilePath = null,
    string? ItemType = null,
    string? MetadataName = null,
    string? MetadataValue = null,
    string? Configuration = null,
    string? NewPath = null);

/// <param name="Imports">Evaluate: the files the project imports from its own folder and the folders above it
/// (Directory.Build.props, obj/*.nuget.g.props...), so the client knows when a cached evaluation is out of date.
/// The SDK's and packages' own files are left out: they only change with an SDK or package update.</param>
internal sealed record HostResponse(
    bool Success,
    string[] Files,
    string[] ProjectReferences,
    string? Error,
    string? AssemblyName,
    string? OutputType,
    string? OutputPath,
    string? ProjectAssetsFile,
    HostItem? Item = null,
    HostDependency[]? Dependencies = null,
    string[]? Folders = null,
    string[]? TargetFrameworks = null,
    bool ProjectChanged = false,
    string[]? Imports = null,
    string? ApplicationId = null);

/// <summary>One entry under a project's Dependencies node, as the project file (evaluated) declares it.
/// Transitive packages and package analyzers aren't here: they only exist after restore, in project.assets.json.</summary>
/// <param name="Kind">One of <see cref="HostDependencyKinds"/>.</param>
/// <param name="Version">Packages: the requested version (or range).</param>
/// <param name="Path">Projects, analyzers and assemblies: the file on disk, when known.</param>
/// <param name="IsImplicit">Added by the SDK rather than written in the project (VS shows these too).</param>
internal sealed record HostDependency(string Kind, string Name, string? Version, string? Path, bool IsImplicit);

internal static class HostDependencyKinds
{
    public const string Framework = "Framework";
    public const string Package = "Package";
    public const string Project = "Project";
    public const string Analyzer = "Analyzer";
    public const string Assembly = "Assembly";
}

/// <param name="ItemType">The file's build action, or null if the project doesn't include it.</param>
/// <param name="AvailableItemTypes">The build actions to offer (the common ones and the project's AvailableItemName).</param>
/// <param name="Metadata">The evaluated values of the metadata the Properties panel shows ("" when not set).</param>
internal sealed record HostItem(
    string? ItemType,
    string[] AvailableItemTypes,
    Dictionary<string, string> Metadata);
