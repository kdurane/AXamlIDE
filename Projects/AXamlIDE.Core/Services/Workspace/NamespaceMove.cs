using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AXamlIDE.Services.CSharp;

namespace AXamlIDE.Services.Workspace;

/// <summary>
/// One file's text before and after a namespace update, and what changed in it (for the confirmation). A file
/// that was skipped has the same text before and after, and says why in <see cref="Changes"/>.
/// </summary>
public sealed record NamespaceFileUpdate(string Path, string OriginalText, string UpdatedText, IReadOnlyList<string> Changes);

/// <summary>
/// Rider's "update namespaces" for a file or folder moved in the explorer. Worked out before the move (so the
/// old folders still exist), applied after it. <see cref="NamespaceFileUpdate.Path"/> is where each file will be
/// once moved.
///
/// What it changes:
///  - In the moved files: the namespace line and x:Class, but only where they matched the old folder (a file
///    with a namespace of its own choosing is left alone). A moved file that still uses something left behind in
///    its old namespace gets a using for it.
///  - Everywhere else in the workspace: <c>Old.Ns.Type</c> becomes <c>New.Ns.Type</c>; a file that used a moved
///    type through <c>using Old.Ns;</c> (or by being in Old.Ns) gets <c>using New.Ns;</c>; and once nothing is
///    left in the old namespace, <c>using Old.Ns;</c> and <c>xmlns:x="using:Old.Ns"</c> point at the new one.
///
/// It reads the text, not the compiled code, so it finds a moved type by its name as a whole word. That can
/// add a using that isn't needed (harmless), which is why every change is shown before it's made.
///
/// Like Visual Studio it only changes what it's sure of, and otherwise leaves the code for the build to point
/// at: an old using is only removed or renamed when every file of every project was read and nothing at all is
/// left in that namespace, and a moved file is skipped (and listed as skipped) when it declares more than one
/// namespace or is half of a partial class whose other half stays behind.
/// </summary>
public static class NamespaceMove
{
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", "packages"
    };

    /// <summary>
    /// The updates for moving <paramref name="source"/> (a file or folder) into <paramref name="targetFolder"/>.
    /// <paramref name="searchRoots"/> are the folders holding the workspace's code: the workspace folder and every
    /// solution project's folder (a solution can list ..\Other\Other.csproj); the moved file's own project is
    /// always looked at too. <paramref name="openTexts"/> holds open documents' text by full path (it wins over the
    /// file on disk). Empty when nothing needs to change.
    /// </summary>
    public static IReadOnlyList<NamespaceFileUpdate> Plan(
        string source, string targetFolder, IReadOnlyList<string> searchRoots, IReadOnlyDictionary<string, string> openTexts)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var sourceParent = Path.GetDirectoryName(source)!;
        var scan = new Scan();
        var moving = Directory.Exists(source)
            ? CodeFiles(source, scan).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal) { source, FileOperations.CodeBehindOf(source) ?? source };
        moving.RemoveWhere(path => !IsCodeFile(path));   // a moved image or text file has no namespace

        var roots = Outermost(searchRoots.Append(ProjectFolderOf(sourceParent) ?? sourceParent));
        var files = new Dictionary<string, FileText>(StringComparer.Ordinal);
        foreach (var path in roots.SelectMany(root => CodeFiles(root, scan)).Concat(moving).Distinct())
        {
            if (Read(path, openTexts) is { } text)
                files[path] = new FileText(path, text, moving.Contains(path)
                    ? Path.Combine(targetFolder, Path.GetRelativePath(sourceParent, path))
                    : path);
            else
                scan.Complete = false;
        }

        var moves = MovedFileChanges(files.Values.Where(f => f.IsMoving).ToList(), DeclaredTypes(files.Values.Where(f => !f.IsMoving)));
        // What stays where it was: the files not moved, and moved ones whose namespace was left as it is.
        var leftBehind = DeclaredTypes(files.Values.Where(f => !f.NamespaceChanged));
        foreach (var move in moves)
            UseLeftBehindTypes(move, files.Values.Where(f => f.IsMoving), leftBehind);
        foreach (var move in moves)
        {
            // Only certain when every file was read: a namespace still used by a file we couldn't see would
            // otherwise lose its usings everywhere.
            var oldGone = scan.Complete
                          && !leftBehind.Keys.Any(ns => ns == move.OldNamespace || ns.StartsWith(move.OldNamespace + ".", StringComparison.Ordinal));
            foreach (var file in files.Values)
            {
                if (FileKinds.IsCSharp(file.Path))
                    UpdateCSharpReferences(file, move, oldGone);
                else
                    UpdateXamlReferences(file, move, oldGone);
            }
        }

        return [.. files.Values.Where(f => f.Changes.Count > 0).Select(f => f.ToUpdate()).OrderBy(u => u.Path, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Whether moving <paramref name="source"/> into <paramref name="targetFolder"/> could change namespaces: it's a
    /// code file or a folder, and the two folders stand for different namespaces. Cheap: no files are read.
    /// </summary>
    public static bool ChangesNamespace(string source, string targetFolder)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        if (!Directory.Exists(source) && !IsCodeFile(source))
            return false;
        var from = ItemTemplates.ProjectNamespaceFor(Path.GetDirectoryName(source)!);
        var to = ItemTemplates.ProjectNamespaceFor(Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetFolder)));
        return from is not null && to is not null && from != to;
    }

    /// <summary>Whether every file and folder looked at could be read.</summary>
    private sealed class Scan
    {
        public bool Complete { get; set; } = true;
    }

    /// <summary>The folders, without any that are inside another (so nothing is read twice).</summary>
    private static List<string> Outermost(IEnumerable<string> folders)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var kept = new List<string>();
        foreach (var folder in folders.Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f))).OrderBy(f => f.Length))
            if (!kept.Any(k => string.Equals(folder, k, comparison) || folder.StartsWith(k + Path.DirectorySeparatorChar, comparison)))
                kept.Add(folder);
        return kept;
    }

    /// <summary>The folder of the project a folder is in (the nearest *.csproj at or above it).</summary>
    private static string? ProjectFolderOf(string folder)
    {
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
        {
            try
            {
                if (dir.Exists && dir.EnumerateFiles("*.csproj").Any())
                    return dir.FullName;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        return null;
    }

    // ---------------------------------------------------------------- the moved files

    /// <summary>A namespace whose types moved, and the names of the types that went.</summary>
    private sealed record MovedNamespace(string OldNamespace, string NewNamespace, HashSet<string> Types);

    /// <summary>
    /// Change the moved files' namespace lines and x:Class, and say which types moved where. A file it can't be
    /// sure about is left as it is, with a note saying why.
    /// </summary>
    private static List<MovedNamespace> MovedFileChanges(List<FileText> moving, Dictionary<string, HashSet<string>> leftBehind)
    {
        var moves = new List<MovedNamespace>();
        foreach (var file in moving.Where(f => FileKinds.IsCSharp(f.Path)))
        {
            if (Namespaces(file) is not var (oldNamespace, newNamespace))
                continue;
            var declarations = CSharpText.Namespaces(file.Text).ToList();
            if (declarations.Count == 0 || declarations[0].Name != oldNamespace)
                continue;   // not named after its folder: leave it as the author chose
            if (declarations.Count > 1)
            {
                file.Note($"skipped: it declares more than one namespace, so {oldNamespace} was left as it is");
                continue;
            }
            var types = CSharpText.DeclaredTypes(file.Text).ToHashSet(StringComparer.Ordinal);
            if (leftBehind.TryGetValue(oldNamespace, out var staying) && types.FirstOrDefault(staying.Contains) is { } split)
            {
                file.Note($"skipped: {split} is also declared in a file staying in {oldNamespace} (a partial class?), so its namespace was left as it is");
                continue;
            }

            file.Replace(declarations[0].Start, oldNamespace.Length, newNamespace, $"namespace {oldNamespace} → {newNamespace}");
            file.NamespaceChanged = true;
            // A using for where it's going (added when an earlier move took a type it uses there) isn't needed now.
            if (CSharpText.Using(file.Text, newNamespace) is { IsGlobal: false } ownUsing)
                file.Replace(ownUsing.LineStart, ownUsing.LineLength, "", $"removed using {newNamespace} (it's in it now)");
            var move = moves.FirstOrDefault(m => m.OldNamespace == oldNamespace && m.NewNamespace == newNamespace);
            if (move is null)
                moves.Add(move = new MovedNamespace(oldNamespace, newNamespace, []));
            move.Types.UnionWith(types);
        }

        foreach (var file in moving.Where(f => !FileKinds.IsCSharp(f.Path)))
        {
            if (Namespaces(file) is not var (oldNamespace, newNamespace))
                continue;
            if (XamlText.Class(file.Text) is { } xClass
                && xClass.Name.StartsWith(oldNamespace + ".", StringComparison.Ordinal)
                && xClass.Name[(oldNamespace.Length + 1)..] is var className
                && !className.Contains('.'))
            {
                // Only alongside its code-behind's namespace, so the two never disagree.
                if (!moves.Any(m => m.OldNamespace == oldNamespace && m.NewNamespace == newNamespace && m.Types.Contains(className)))
                    continue;
                file.Replace(xClass.Start, oldNamespace.Length, newNamespace,
                    $"x:Class {xClass.Name} → {newNamespace}{xClass.Name[oldNamespace.Length..]}");
            }
        }
        return moves;
    }

    /// <summary>The namespaces a moved file's folders stand for, before and after; null when they're the same.</summary>
    private static (string Old, string New)? Namespaces(FileText file)
    {
        var oldNamespace = ItemTemplates.ProjectNamespaceFor(Path.GetDirectoryName(file.Path)!);
        var newNamespace = ItemTemplates.ProjectNamespaceFor(Path.GetDirectoryName(file.NewPath)!);
        return oldNamespace is null || newNamespace is null || oldNamespace == newNamespace ? null : (oldNamespace, newNamespace);
    }

    /// <summary>A moved C# file that uses types left behind in its old namespace needs a using for it now.</summary>
    private static void UseLeftBehindTypes(MovedNamespace move, IEnumerable<FileText> moving, Dictionary<string, HashSet<string>> leftBehind)
    {
        if (!leftBehind.TryGetValue(move.OldNamespace, out var types) || IsSameOrInside(move.NewNamespace, move.OldNamespace))
            return;   // nothing left behind, or the new namespace is inside the old one and sees it anyway
        foreach (var file in moving)
        {
            if (!FileKinds.IsCSharp(file.Path)
                || !file.NamespaceChanged
                || CSharpText.Namespace(file.Text)?.Name != move.OldNamespace
                || CSharpText.HasUsing(file.Text, move.OldNamespace)
                || UsedTypes(file.Text, types) is not { Count: > 0 } used)
                continue;
            file.AddUsing(move.OldNamespace, used);
        }
    }

    // ---------------------------------------------------------------- everyone else

    private static void UpdateCSharpReferences(FileText file, MovedNamespace move, bool oldGone)
    {
        if (file.NamespaceChanged)
            return;   // a moved file: done above

        // Old.Ns.Type → New.Ns.Type, wherever it's written out in full. Not where Old.Ns.Type is really the new
        // namespace (a type moved into a folder named after it): in a plain using or namespace line (those only
        // ever name namespaces), or followed by one of the moved types (already pointing at the new namespace).
        var namespaceNames = CSharpText.NamespaceNames(file.Text);
        foreach (var type in move.Types)
            foreach (var at in Words.FindQualified(file.Text, move.OldNamespace, type))
            {
                var end = at + move.OldNamespace.Length + 1 + type.Length;
                if (move.NewNamespace == $"{move.OldNamespace}.{type}"
                    && (namespaceNames.Any(span => at >= span.Start && at < span.End)
                        || FollowedByType(file.Text, end, move.Types)))
                    continue;
                file.Replace(at, move.OldNamespace.Length, move.NewNamespace, $"{move.OldNamespace}.{type} → {move.NewNamespace}.{type}");
            }

        var fileNamespace = CSharpText.Namespace(file.Text)?.Name ?? "";
        var seesNew = CSharpText.HasUsing(file.Text, move.NewNamespace) || IsSameOrInside(fileNamespace, move.NewNamespace);
        var oldUsing = CSharpText.Using(file.Text, move.OldNamespace);

        if (oldUsing is not null && oldGone)
        {
            // Nothing is left in the old namespace, so its using would be an error now.
            if (seesNew || file.AddsUsing(move.NewNamespace))
                file.Replace(oldUsing.LineStart, oldUsing.LineLength, "", $"removed using {move.OldNamespace} (nothing is left in it)");
            else
                file.Replace(oldUsing.Start, move.OldNamespace.Length, move.NewNamespace, $"using {move.OldNamespace} → {move.NewNamespace}");
            return;
        }

        // Not sure the old namespace is empty: keep its using and add the new one beside it.
        if (oldUsing is { IsGlobal: true } && !seesNew)
        {
            // Other files rely on it: give them the new namespace the same way.
            file.AddGlobalUsingAfter(oldUsing, move.NewNamespace);
            return;
        }
        var seesOld = oldUsing is not null || IsSameOrInside(fileNamespace, move.OldNamespace);
        if (seesOld && !seesNew && UsedTypes(file.Text, move.Types) is { Count: > 0 } used)
            file.AddUsing(move.NewNamespace, used);
    }

    private static void UpdateXamlReferences(FileText file, MovedNamespace move, bool oldGone)
    {
        foreach (var xmlns in XamlText.Namespaces(file.Text).Where(x => x.Namespace == move.OldNamespace))
        {
            if (oldGone)
            {
                file.Replace(xmlns.NamespaceStart, move.OldNamespace.Length, move.NewNamespace,
                    $"xmlns:{xmlns.Prefix} → using:{move.NewNamespace}");
                continue;
            }

            // Some types stay in the old namespace: the moved ones get a prefix of their own.
            var uses = move.Types.SelectMany(type => Words.FindPrefixed(file.Text, xmlns.Prefix, type).Select(at => (at, type))).ToList();
            if (uses.Count == 0)
                continue;
            var prefix = XamlText.Namespaces(file.Text).FirstOrDefault(x => x.Namespace == move.NewNamespace)?.Prefix
                         ?? file.AddXmlns(xmlns, move.NewNamespace);
            foreach (var (at, type) in uses)
                file.Replace(at, xmlns.Prefix.Length, prefix, $"{xmlns.Prefix}:{type} → {prefix}:{type}");
        }
    }

    /// <summary>Which of <paramref name="types"/> the text mentions, by name as a whole word.</summary>
    private static List<string> UsedTypes(string text, IEnumerable<string> types)
        => [.. types.Where(type => Words.Contains(text, type)).Order(StringComparer.Ordinal)];

    /// <summary>Whether the text at <paramref name="at"/> is ".Name" for one of <paramref name="types"/>.</summary>
    private static bool FollowedByType(string text, int at, HashSet<string> types)
    {
        if (at >= text.Length || text[at] != '.')
            return false;
        var end = at + 1;
        while (end < text.Length && Words.IsIdentifierChar(text[end]))
            end++;
        return types.Contains(text[(at + 1)..end]);
    }

    /// <summary>Code in namespace A.B.C can use A.B's types without a using.</summary>
    private static bool IsSameOrInside(string fileNamespace, string ns)
        => fileNamespace == ns || fileNamespace.StartsWith(ns + ".", StringComparison.Ordinal);

    /// <summary>The types each namespace declares, from the given C# files.</summary>
    private static Dictionary<string, HashSet<string>> DeclaredTypes(IEnumerable<FileText> files)
    {
        var byNamespace = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var file in files.Where(f => FileKinds.IsCSharp(f.Path)))
        {
            // A file with several namespaces counts its types in each: too many is safe (a using kept), too few isn't.
            foreach (var ns in CSharpText.Namespaces(file.Text).Select(n => n.Name).Distinct())
            {
                if (!byNamespace.TryGetValue(ns, out var types))
                    byNamespace[ns] = types = [];
                types.UnionWith(CSharpText.DeclaredTypes(file.Text));
            }
        }
        return byNamespace;
    }

    // ---------------------------------------------------------------- files

    /// <summary>Every .cs and .axaml file under a folder, skipping bin, obj and hidden folders.</summary>
    private static IEnumerable<string> CodeFiles(string folder, Scan scan)
    {
        var folders = new Stack<string>([Path.GetFullPath(folder)]);
        while (folders.TryPop(out var current))
        {
            string[] here, below;
            try
            {
                here = Directory.GetFiles(current);
                below = Directory.GetDirectories(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                scan.Complete = false;
                continue;
            }
            foreach (var file in here.Where(IsCodeFile))
                yield return file;
            foreach (var child in below)
            {
                var name = Path.GetFileName(child);
                if (!SkippedFolders.Contains(name) && !name.StartsWith('.'))
                    folders.Push(child);
            }
        }
    }

    private static bool IsCodeFile(string path)
        => FileKinds.IsCode(path);

    private static string? Read(string path, IReadOnlyDictionary<string, string> openTexts)
    {
        if (openTexts.TryGetValue(path, out var open))
            return open;
        try
        {
            return new FileInfo(path).Length > 2 * 1024 * 1024 ? null : File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A file being looked at: its text, where it will be, and the edits collected for it so far.</summary>
    private sealed class FileText(string path, string text, string newPath)
    {
        private readonly HashSet<string> _addedUsings = [];

        public string Path { get; } = path;
        public string Text { get; } = text;
        public string NewPath { get; } = newPath;
        public bool IsMoving => Path != NewPath;
        /// <summary>A moved C# file whose namespace line is being changed (not one skipped or with its own namespace).</summary>
        public bool NamespaceChanged { get; set; }
        public List<TextEdit> Edits { get; } = [];
        public List<string> Changes { get; } = [];

        public void Replace(int offset, int length, string replacement, string change)
        {
            if (Edits.Any(e => e.Offset < offset + length && offset < e.Offset + e.Length))
                return;   // something already changed this text
            Edits.Add(new TextEdit(offset, length, replacement));
            if (!Changes.Contains(change))
                Changes.Add(change);
        }

        /// <summary>Add <c>using ns;</c> (once), in order among the usings at the top; the change names the types it's for.</summary>
        public void AddUsing(string ns, IReadOnlyList<string> forTypes)
        {
            if (!_addedUsings.Add(ns))
                return;
            var (offset, line) = CSharpText.PlaceForUsing(Text, ns);
            Edits.Add(new TextEdit(offset, 0, line));
            Changes.Add($"added using {ns} (for {string.Join(", ", forTypes)})");
        }

        public bool AddsUsing(string ns) => _addedUsings.Contains(ns);

        /// <summary>Something left alone on purpose, to show in the confirmation.</summary>
        public void Note(string why) => Changes.Add(why);

        /// <summary>Add <c>global using ns;</c> on the line after <paramref name="existing"/> (once).</summary>
        public void AddGlobalUsingAfter(CSharpText.UsingDirective existing, string ns)
        {
            if (!_addedUsings.Add(ns))
                return;
            var end = existing.LineStart + existing.LineLength;
            var newline = Text.Contains("\r\n") ? "\r\n" : "\n";
            Edits.Add(end > 0 && Text[end - 1] == '\n'
                ? new TextEdit(end, 0, $"global using {ns};{newline}")
                : new TextEdit(end, 0, $"{newline}global using {ns};"));
            Changes.Add($"added global using {ns}");
        }

        /// <summary>Declare an xmlns for <paramref name="ns"/> just after the <paramref name="existing"/> one; returns its prefix.</summary>
        public string AddXmlns(XamlText.Xmlns existing, string ns)
        {
            var last = ns[(ns.LastIndexOf('.') + 1)..];
            var basePrefix = char.ToLowerInvariant(last[0]) + last[1..];
            var taken = XamlText.Namespaces(Text).Select(x => x.Prefix).ToHashSet();
            var prefix = basePrefix;
            for (var n = 2; taken.Contains(prefix); n++)
                prefix = basePrefix + n;
            // On a line of its own, lined up with the existing one, when that one starts its line.
            var lineStart = Text.LastIndexOf('\n', existing.Start) + 1;
            var indent = Text[lineStart..existing.Start];
            var separator = indent.All(char.IsWhiteSpace) ? (Text.Contains("\r\n") ? "\r\n" : "\n") + indent : " ";
            Edits.Add(new TextEdit(existing.End, 0, $"{separator}xmlns:{prefix}=\"using:{ns}\""));
            Changes.Add($"added xmlns:{prefix}=\"using:{ns}\"");
            return prefix;
        }

        public NamespaceFileUpdate ToUpdate()
        {
            var text = Text;
            foreach (var edit in Edits.OrderByDescending(e => e.Offset).ThenByDescending(e => e.Length))
                text = text.Remove(edit.Offset, edit.Length).Insert(edit.Offset, edit.Replacement);
            return new NamespaceFileUpdate(NewPath, Text, text, Changes);
        }
    }
}

/// <summary>Finding namespaces, usings and type declarations in C# text, line by line (no parser, no regex).</summary>
internal static class CSharpText
{
    /// <summary>A namespace declaration's name, and where the name starts.</summary>
    public sealed record NamespaceDeclaration(string Name, int Start);

    /// <summary>A using directive: where the namespace name starts, and the whole line (with its line break).</summary>
    public sealed record UsingDirective(string Namespace, int Start, int LineStart, int LineLength, bool IsGlobal);

    /// <summary>The first <c>namespace X</c> (block or file-scoped).</summary>
    public static NamespaceDeclaration? Namespace(string text) => Namespaces(text).FirstOrDefault();

    /// <summary>Every <c>namespace X</c> in the file, in order.</summary>
    public static IEnumerable<NamespaceDeclaration> Namespaces(string text)
    {
        foreach (var (start, end) in Lines(text))
        {
            var i = SkipSpaces(text, start, end);
            if (!Words.At(text, i, "namespace") || i + 9 >= end || !char.IsWhiteSpace(text[i + 9]))
                continue;
            var nameStart = SkipSpaces(text, i + 9, end);
            var nameEnd = nameStart;
            while (nameEnd < end && (Words.IsIdentifierChar(text[nameEnd]) || text[nameEnd] == '.'))
                nameEnd++;
            if (nameEnd > nameStart)
                yield return new NamespaceDeclaration(text[nameStart..nameEnd], nameStart);
        }
    }

    /// <summary>Where namespace names are written in namespace lines and plain (not alias or static) usings.</summary>
    public static List<(int Start, int End)> NamespaceNames(string text)
        => [.. Namespaces(text).Select(n => (n.Start, n.Start + n.Name.Length)),
            .. Usings(text).Select(u => (u.Start, u.Start + u.Namespace.Length))];

    public static bool HasUsing(string text, string ns) => Using(text, ns) is not null;

    /// <summary><c>using ns;</c> or <c>global using ns;</c> in this file (not aliases or using static).</summary>
    public static UsingDirective? Using(string text, string ns)
        => Usings(text).FirstOrDefault(u => u.Namespace == ns);

    private static IEnumerable<UsingDirective> Usings(string text)
    {
        foreach (var (start, end) in Lines(text))
        {
            var i = SkipSpaces(text, start, end);
            var isGlobal = Words.At(text, i, "global");
            if (isGlobal)
                i = SkipSpaces(text, i + 6, end);
            if (!Words.At(text, i, "using") || i + 5 >= end || !char.IsWhiteSpace(text[i + 5]))
                continue;
            var nameStart = SkipSpaces(text, i + 5, end);
            var semicolon = text.IndexOf(';', nameStart, end - nameStart);
            if (semicolon < 0)
                continue;
            var name = text[nameStart..semicolon].Trim();
            if (name.Length == 0 || name.Contains('=') || name.Contains(' ') || name.Contains('('))
                continue;   // an alias, using static, or a using statement
            var lineEnd = end < text.Length && text[end] == '\r' ? end + 1 : end;
            if (lineEnd < text.Length && text[lineEnd] == '\n')
                lineEnd++;
            yield return new UsingDirective(name, nameStart, start, lineEnd - start, isGlobal);
        }
    }

    /// <summary>Where to insert <c>using ns;</c>: alphabetically among the file's usings, else above the namespace.</summary>
    public static (int Offset, string Text) PlaceForUsing(string text, string ns)
    {
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var usings = Usings(text).Where(u => !u.IsGlobal).ToList();
        if (usings.Count > 0)
        {
            var after = usings.FirstOrDefault(u => string.CompareOrdinal(u.Namespace, ns) > 0);
            if (after is not null)
                return (after.LineStart, $"using {ns};{newline}");
            var last = usings[^1];
            var end = last.LineStart + last.LineLength;
            return end > 0 && text[end - 1] == '\n' ? (end, $"using {ns};{newline}") : (end, $"{newline}using {ns};");
        }
        if (Namespace(text) is { } declaration)
        {
            var lineStart = text.LastIndexOf('\n', Math.Max(declaration.Start - 1, 0)) + 1;
            return (lineStart, $"using {ns};{newline}{newline}");
        }
        return (0, $"using {ns};{newline}{newline}");
    }

    /// <summary>
    /// The names after class, record, struct, interface and enum, for types directly in a namespace. Nested types
    /// are left out: code elsewhere reaches them through the outer type, so they never need a using, and their
    /// names are often plain words (View, Layout) that would match all sorts of unrelated files.
    /// </summary>
    public static IEnumerable<string> DeclaredTypes(string text)
    {
        var nested = NestedSpans(text);
        foreach (var keyword in (string[])["class", "record", "struct", "interface", "enum"])
        {
            foreach (var at in Words.Find(text, keyword))
            {
                if (InComment(text, at))
                    continue;   // "the class that ..." in a doc comment isn't a type called "that"
                if (nested.Any(span => at > span.Start && at < span.End))
                    continue;
                var i = at + keyword.Length;
                var name = NextWord(text, ref i);
                if (keyword == "record" && name is "class" or "struct")
                    name = NextWord(text, ref i);   // record struct Foo
                if (name.Length > 0 && name is not ("class" or "struct") && !char.IsDigit(name[0]))
                    yield return name;
            }
        }
    }

    private static string NextWord(string text, ref int i)
    {
        while (i < text.Length && char.IsWhiteSpace(text[i]))
            i++;
        var start = i;
        while (i < text.Length && Words.IsIdentifierChar(text[i]))
            i++;
        return text[start..i];
    }

    /// <summary>
    /// The outermost brace blocks that aren't a namespace's: the bodies of top-level types, where anything declared
    /// is nested. Skips comments, strings and chars (roughly: enough to keep the braces counted right).
    /// </summary>
    private static List<(int Start, int End)> NestedSpans(string text)
    {
        var spans = new List<(int Start, int End)>();
        var namespaceBraces = new Stack<bool>();   // each open brace: is it a namespace's?
        var typeBodyStart = -1;
        var statementStart = 0;   // just after the last ; { or }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                var end = text.IndexOf('\n', i);
                i = end < 0 ? text.Length : end;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 1;
                continue;
            }
            if (c is '"' or '\'')
            {
                i = SkipQuoted(text, i);
                continue;
            }
            if (c == '{')
            {
                var isNamespace = typeBodyStart < 0 && IsNamespaceHeader(text, statementStart, i);
                if (typeBodyStart < 0 && !isNamespace && namespaceBraces.All(n => n))
                    typeBodyStart = i;
                namespaceBraces.Push(isNamespace);
                statementStart = i + 1;
            }
            else if (c == '}')
            {
                if (namespaceBraces.Count > 0)
                    namespaceBraces.Pop();
                if (typeBodyStart >= 0 && namespaceBraces.All(n => n))
                {
                    spans.Add((typeBodyStart, i));
                    typeBodyStart = -1;
                }
                statementStart = i + 1;
            }
            else if (c == ';')
                statementStart = i + 1;
        }
        if (typeBodyStart >= 0)
            spans.Add((typeBodyStart, text.Length));
        return spans;
    }

    /// <summary>Whether the code from <paramref name="start"/> to the brace at <paramref name="brace"/> is "namespace X".</summary>
    private static bool IsNamespaceHeader(string text, int start, int brace)
    {
        foreach (var at in Words.Find(text[start..brace], "namespace"))
            if (!InComment(text, start + at))
                return true;
        return false;
    }

    /// <summary>The index of the closing quote of the string or char starting at <paramref name="i"/> (verbatim and raw strings too).</summary>
    private static int SkipQuoted(string text, int i)
    {
        var quote = text[i];
        if (quote == '"' && i + 2 < text.Length && text[i + 1] == '"' && text[i + 2] == '"')
        {
            // Raw string: as many quotes close it as opened it.
            var count = 0;
            while (i + count < text.Length && text[i + count] == '"')
                count++;
            var end = text.IndexOf(new string('"', count), i + count, StringComparison.Ordinal);
            return end < 0 ? text.Length : end + count - 1;
        }
        var verbatim = quote == '"' && i > 0 && (text[i - 1] == '@' || (text[i - 1] == '$' && i > 1 && text[i - 2] == '@'));
        for (var j = i + 1; j < text.Length; j++)
        {
            if (text[j] == '\n' && !verbatim)
                return j;   // unterminated: stop at the line's end
            if (!verbatim && text[j] == '\\')
                j++;
            else if (text[j] == quote)
            {
                if (verbatim && j + 1 < text.Length && text[j + 1] == '"')
                    j++;
                else
                    return j;
            }
        }
        return text.Length;
    }

    /// <summary>After // on its line, or on a line that starts with * (inside a /* */ block).</summary>
    private static bool InComment(string text, int at)
    {
        var lineStart = text.LastIndexOf('\n', Math.Max(at - 1, 0)) + 1;
        if (at == 0)
            lineStart = 0;
        var before = text.AsSpan(lineStart, at - lineStart);
        return before.Contains("//", StringComparison.Ordinal) || before.TrimStart().StartsWith("*") || before.TrimStart().StartsWith("/*");
    }

    private static int SkipSpaces(string text, int i, int end)
    {
        while (i < end && (text[i] == ' ' || text[i] == '\t'))
            i++;
        return i;
    }

    /// <summary>Each line's start and end (before "\r\n" or "\n").</summary>
    private static IEnumerable<(int Start, int End)> Lines(string text)
    {
        var start = 0;
        while (start <= text.Length)
        {
            var newline = text.IndexOf('\n', start);
            var end = newline < 0 ? text.Length : newline;
            yield return (start, end > start && text[end - 1] == '\r' ? end - 1 : end);
            if (newline < 0)
                yield break;
            start = newline + 1;
        }
    }
}

/// <summary>Finding x:Class and xmlns declarations in AXAML text.</summary>
internal static class XamlText
{
    public sealed record ClassName(string Name, int Start);

    /// <summary>An xmlns declaration pointing at a CLR namespace, from its "xmlns:" (Start) to just after its closing quote (End).</summary>
    public sealed record Xmlns(string Prefix, string Namespace, int Start, int NamespaceStart, int End);

    public static ClassName? Class(string text)
    {
        var at = text.IndexOf("x:Class=\"", StringComparison.Ordinal);
        if (at < 0)
            return null;
        var start = at + 9;
        var end = text.IndexOf('"', start);
        return end < 0 ? null : new ClassName(text[start..end], start);
    }

    /// <summary>Every <c>xmlns:prefix="using:Ns"</c> (and <c>clr-namespace:Ns;assembly=...</c>).</summary>
    public static IEnumerable<Xmlns> Namespaces(string text)
    {
        var at = 0;
        while ((at = text.IndexOf("xmlns:", at, StringComparison.Ordinal)) >= 0)
        {
            var start = at;
            var prefixStart = at + 6;
            at = prefixStart;
            var equals = text.IndexOf('=', prefixStart);
            if (equals < 0)
                yield break;
            var prefix = text[prefixStart..equals].Trim();
            if (equals + 1 >= text.Length || text[equals + 1] is not ('"' or '\''))
                continue;
            var quote = text[equals + 1];
            var valueStart = equals + 2;
            var valueEnd = text.IndexOf(quote, valueStart);
            if (valueEnd < 0)
                yield break;

            foreach (var scheme in (string[])["using:", "clr-namespace:"])
            {
                if (string.CompareOrdinal(text, valueStart, scheme, 0, scheme.Length) != 0)
                    continue;
                var nsStart = valueStart + scheme.Length;
                var nsEnd = text.IndexOf(';', nsStart, valueEnd - nsStart);
                yield return new Xmlns(prefix, text[nsStart..(nsEnd < 0 ? valueEnd : nsEnd)], start, nsStart, valueEnd + 1);
            }
        }
    }
}

/// <summary>Whole-word searches: "View" in "MainView" or "Views" isn't a match.</summary>
internal static class Words
{
    public static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    public static bool At(string text, int offset, string word)
        => offset >= 0 && offset + word.Length <= text.Length
           && string.CompareOrdinal(text, offset, word, 0, word.Length) == 0
           && (offset + word.Length == text.Length || !IsIdentifierChar(text[offset + word.Length]))
           && (offset == 0 || !IsIdentifierChar(text[offset - 1]));

    public static IEnumerable<int> Find(string text, string word)
    {
        for (var at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + word.Length, StringComparison.Ordinal))
            if (At(text, at, word))
                yield return at;
    }

    public static bool Contains(string text, string word) => Find(text, word).Any();

    /// <summary>Where <c>ns.Type</c> is written in full (the offset of ns), not as part of a longer name.</summary>
    public static IEnumerable<int> FindQualified(string text, string ns, string type)
        => Find(text, type)
            .Where(at => at > ns.Length && text[at - 1] == '.'
                         && string.CompareOrdinal(text, at - 1 - ns.Length, ns, 0, ns.Length) == 0
                         && (at - 1 - ns.Length == 0 || !(IsIdentifierChar(text[at - 2 - ns.Length]) || text[at - 2 - ns.Length] == '.')))
            .Select(at => at - 1 - ns.Length);

    /// <summary>Where <c>prefix:Type</c> appears in XAML (the offset of prefix); <c>prefix|Type</c> with '|', as style selectors write it.</summary>
    public static IEnumerable<int> FindPrefixed(string text, string prefix, string type, char separator = ':')
        => Find(text, type)
            .Where(at => at > prefix.Length && text[at - 1] == separator
                         && string.CompareOrdinal(text, at - 1 - prefix.Length, prefix, 0, prefix.Length) == 0
                         && (at - 1 - prefix.Length == 0 || !(IsIdentifierChar(text[at - 2 - prefix.Length]) || text[at - 2 - prefix.Length] == separator)))
            .Select(at => at - 1 - prefix.Length);
}
