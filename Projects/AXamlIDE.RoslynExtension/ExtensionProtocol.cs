using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace AXamlIDE.RoslynExtension;

// The messages between the IDE and its extension inside the Roslyn language server. Shared (linked into
// AXamlIDE.Core) so the two sides can't drift. The server passes each message as JSON text
// (workspace/_vs_dispatchExtensionMessage { messageName, message }) and serializes the handler's answer with
// System.Text.Json's defaults, so the names here are fixed with attributes.

/// <summary>The handlers' message names: the server registers each handler under its type's full name.</summary>
public static class ExtensionMessages
{
    public const string Projects = "AXamlIDE.RoslynExtension.ProjectsHandler";
    public const string ProjectDiagnostics = "AXamlIDE.RoslynExtension.ProjectDiagnosticsHandler";
    public const string ProjectCompilationDiagnostics = "AXamlIDE.RoslynExtension.ProjectCompilationDiagnosticsHandler";
    public const string ProjectTests = "AXamlIDE.RoslynExtension.ProjectTestsHandler";
    public const string UnusedSymbols = "AXamlIDE.RoslynExtension.UnusedSymbolsHandler";
    public const string HotReloadStart = "AXamlIDE.RoslynExtension.HotReloadStartHandler";
    public const string HotReloadUpdate = "AXamlIDE.RoslynExtension.HotReloadUpdateHandler";
    public const string HotReloadEnd = "AXamlIDE.RoslynExtension.HotReloadEndHandler";
}

/// <summary>
/// Ask for the solution's projects and their versions (cheap: no analysis). Projects with a document at one of
/// <see cref="PriorityPaths"/> (the open files) come first, so they're checked first.
/// </summary>
public sealed record ProjectsRequest(
    [property: JsonPropertyName("priorityPaths")] IReadOnlyList<string> PriorityPaths);

public sealed record ProjectsResponse(
    [property: JsonPropertyName("projects")] IReadOnlyList<ProjectEntry> Projects);

/// <summary>
/// One project. <see cref="Version"/> changes whenever anything in it or a project it depends on does (a document,
/// an .editorconfig, a reference, an option), so a project whose version is the same needs no new check.
/// </summary>
public sealed record ProjectEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("filePath")] string? FilePath,
    [property: JsonPropertyName("version")] string Version);

/// <summary>
/// Ask for one project's compiler diagnostics (errors, warnings and messages; not hidden ones). Two messages take it:
/// <see cref="ExtensionMessages.ProjectDiagnostics"/> checks each file (quick, and only the changed files after an
/// edit); <see cref="ExtensionMessages.ProjectCompilationDiagnostics"/> compiles the whole project and answers with
/// just what the files' checks can't see (unused fields CS0169/CS0414/CS0649, no Main CS5001...), so it's slower and
/// is asked second.
/// </summary>
public sealed record ProjectDiagnosticsRequest(
    [property: JsonPropertyName("projectId")] string ProjectId);

/// <summary>
/// Every file of the project that has a diagnostic (a file that isn't listed has none). <see cref="Version"/> is the
/// project's version these are for. Diagnostics that belong to no file (a bad reference, an option) are listed under
/// the project file. <see cref="Found"/> is false if there's no such project any more. <see cref="Checked"/> is how
/// many files were checked again (the rest came from what the extension kept), and <see cref="Milliseconds"/> how long
/// it took, for the log.
/// </summary>
public sealed record ProjectDiagnosticsResponse(
    [property: JsonPropertyName("found")] bool Found,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("files")] IReadOnlyList<FileDiagnostics> Files,
    [property: JsonPropertyName("checked")] int Checked = 0,
    [property: JsonPropertyName("milliseconds")] long Milliseconds = 0);

public sealed record FileDiagnostics(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("diagnostics")] IReadOnlyList<ExtensionDiagnostic> Diagnostics);

/// <summary>A diagnostic in the LSP's shape, so the IDE reads it as it reads the server's own.</summary>
public sealed record ExtensionDiagnostic(
    [property: JsonPropertyName("range")] ExtensionRange Range,
    [property: JsonPropertyName("severity")] int Severity,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("codeDescription"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExtensionCodeDescription? CodeDescription,
    [property: JsonPropertyName("tags"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<int>? Tags);

public sealed record ExtensionRange(
    [property: JsonPropertyName("start")] ExtensionPosition Start,
    [property: JsonPropertyName("end")] ExtensionPosition End);

public sealed record ExtensionPosition(
    [property: JsonPropertyName("line")] int Line,
    [property: JsonPropertyName("character")] int Character);

public sealed record ExtensionCodeDescription(
    [property: JsonPropertyName("href")] string Href);

/// <summary>Ask for one project's test methods, read from its code (unsaved edits included; nothing is built).</summary>
public sealed record ProjectTestsRequest(
    [property: JsonPropertyName("projectId")] string ProjectId);

/// <summary>
/// The project's tests: each method with a test attribute of xUnit, NUnit, MSTest or TUnit (or one derived from those),
/// in every class that can run (not abstract), inherited ones included. <see cref="Version"/> is the project's version
/// these are for; <see cref="Found"/> is false if there's no such project any more.
/// </summary>
public sealed record ProjectTestsResponse(
    [property: JsonPropertyName("found")] bool Found,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("tests")] IReadOnlyList<TestMethodEntry> Tests);

/// <summary>
/// One test method. <see cref="ClassName"/> is as the test frameworks name it: "Ns.Class", a nested class
/// "Ns.Outer+Inner". <see cref="IsDataDriven"/>: it runs once per data row ([Theory], [TestCase], [DataRow]...), so a
/// run reports cases under it. <see cref="Path"/> and the 0-based <see cref="Line"/> and <see cref="Column"/> are
/// where its name is written (no path for a method inherited from a compiled base class).
/// </summary>
public sealed record TestMethodEntry(
    [property: JsonPropertyName("className")] string ClassName,
    [property: JsonPropertyName("methodName")] string MethodName,
    [property: JsonPropertyName("isDataDriven")] bool IsDataDriven,
    [property: JsonPropertyName("path")] string? Path,
    [property: JsonPropertyName("line")] int Line,
    [property: JsonPropertyName("column")] int Column);

/// <summary>
/// Ask for the solution's public and internal types and members that nothing in the solution uses (Roslyn's own
/// IDE0051 covers private ones). Part of Analyze > Run Code Analysis on Solution: one pass over every file.
/// <see cref="Projects"/> limits it to those project ids; empty for every project.
/// </summary>
public sealed record UnusedSymbolsRequest(
    [property: JsonPropertyName("projects")] IReadOnlyList<string> Projects);

/// <summary>The unused symbols by file; <see cref="Checked"/> files were read, in <see cref="Milliseconds"/>.</summary>
public sealed record UnusedSymbolsResponse(
    [property: JsonPropertyName("files")] IReadOnlyList<UnusedSymbolFile> Files,
    [property: JsonPropertyName("checked")] int Checked,
    [property: JsonPropertyName("milliseconds")] long Milliseconds);

public sealed record UnusedSymbolFile(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("symbols")] IReadOnlyList<UnusedSymbol> Symbols);

/// <summary>
/// One unused symbol: its <see cref="Name"/> as written, what it is (<see cref="Kind"/>: "class", "method",
/// "property"...), how visible (<see cref="Accessibility"/>: "public", "internal"...), and where its name is.
/// </summary>
public sealed record UnusedSymbol(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("accessibility")] string Accessibility,
    [property: JsonPropertyName("containingType")] string? ContainingType,
    [property: JsonPropertyName("range")] ExtensionRange Range);

/// <summary>
/// C# hot reload: start a session for a program just started from its build (the solution now is what it was built
/// from). <see cref="Capabilities"/> are the edits its runtime can take (MetadataUpdater's: "Baseline
/// AddMethodToExistingType ..."). A session already going is ended first.
/// </summary>
public sealed record HotReloadStartRequest(
    [property: JsonPropertyName("capabilities")] IReadOnlyList<string> Capabilities);

public sealed record HotReloadStartResponse(
    [property: JsonPropertyName("started")] bool Started,
    [property: JsonPropertyName("error")] string? Error);

/// <summary>Work out the changes since the session started (or the last update) as deltas for the running program.</summary>
public sealed record HotReloadUpdateRequest(
    [property: JsonPropertyName("unused")] bool Unused = false);

/// <summary>
/// <see cref="Status"/>: "ready" (apply <see cref="Updates"/>; they're taken as applied from now on), "none" (nothing
/// changed that the program runs), "blocked" (an error or an edit a running program can't take, in
/// <see cref="Problems"/>: needs a restart, or fixing), "nosession", or "failed" (<see cref="Error"/>).
/// </summary>
public sealed record HotReloadUpdateResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("updates")] IReadOnlyList<HotReloadModuleUpdate> Updates,
    [property: JsonPropertyName("problems")] IReadOnlyList<HotReloadProblem> Problems,
    [property: JsonPropertyName("error")] string? Error = null);

/// <summary>One assembly's changes (MetadataUpdater.ApplyUpdate's arguments, base64), and the types they touch (tokens).</summary>
public sealed record HotReloadModuleUpdate(
    [property: JsonPropertyName("module")] Guid Module,
    [property: JsonPropertyName("metadata")] string MetadataDelta,
    [property: JsonPropertyName("il")] string ILDelta,
    [property: JsonPropertyName("pdb")] string PdbDelta,
    [property: JsonPropertyName("types")] IReadOnlyList<int> UpdatedTypes);

/// <summary>Why an update can't be applied (or a warning about it); lines and columns from 1, 0 when it has no place.</summary>
public sealed record HotReloadProblem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("path")] string? Path,
    [property: JsonPropertyName("line")] int Line,
    [property: JsonPropertyName("column")] int Column,
    [property: JsonPropertyName("isError")] bool IsError);

/// <summary>The program ended: end its session.</summary>
public sealed record HotReloadEndRequest(
    [property: JsonPropertyName("unused")] bool Unused = false);

public sealed record HotReloadEndResponse(
    [property: JsonPropertyName("ended")] bool Ended);
