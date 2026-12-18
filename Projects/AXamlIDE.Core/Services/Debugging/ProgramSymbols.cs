using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;

namespace AXamlIDE.Services.Debugging;

/// <summary>
/// What the debugged program's PDBs (the portable ones in its output folder) say about its source, for the two places
/// the debugger's own answer falls short:
///  - <see cref="StatementColumn"/>: where a line breakpoint goes. SharpDbg puts a breakpoint on a line such as
///    <c>var evens = items.Where(x => x % 2 == 0).ToList();</c> inside the lambda, so it stops once per item and never
///    on the statement. A breakpoint goes on the first thing that starts on the line; sending that column does the same.
///  - <see cref="GeneratedSourceFile"/>: code from source generators ([ObservableProperty] setters, [RelayCommand]s)
///    is the project's own, so stepping goes through it, but its file (under obj/) isn't on disk. The C# is embedded
///    in the PDB, so it's written out (read-only, beside decompiled code) and the stop is shown there.
/// </summary>
public sealed class ProgramSymbols
{
    private static readonly Guid EmbeddedSource = new("0E8A571B-6926-466E-B4AD-8AB04611F5FE");
    private static readonly StringComparison PathComparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private readonly string _folder;
    private readonly object _gate = new();
    private readonly Dictionary<string, (DateTime Written, MetadataReaderProvider? Provider)> _pdbs = new(StringComparer.Ordinal);

    /// <param name="programPath">The program being debugged; its folder holds the PDBs of it and its project references.</param>
    public ProgramSymbols(string programPath) => _folder = Path.GetDirectoryName(Path.GetFullPath(programPath)) ?? ".";

    /// <summary>
    /// The column (from 1) where the first sequence point that starts on <paramref name="line"/> of the file begins,
    /// across all methods (the statement, ahead of a lambda in it); null when none starts there or no PDB has the file.
    /// </summary>
    public int? StatementColumn(string sourcePath, int line)
    {
        lock (_gate)
        {
            int? column = null;
            foreach (var reader in Readers())
            {
                if (FindDocument(reader, sourcePath) is not { } document)
                    continue;
                foreach (var handle in reader.MethodDebugInformation)
                {
                    var information = reader.GetMethodDebugInformation(handle);
                    if (information.SequencePointsBlob.IsNil)
                        continue;
                    foreach (var point in information.GetSequencePoints())
                    {
                        if (point.IsHidden || point.StartLine != line)
                            continue;
                        var pointDocument = point.Document.IsNil ? information.Document : point.Document;
                        if (pointDocument == document && (column is null || point.StartColumn < column))
                            column = point.StartColumn;
                    }
                }
            }
            return column;
        }
    }

    /// <summary>
    /// A file to show for a frame whose file isn't on disk but whose source is embedded in a PDB (generated code):
    /// written under DecompiledSources.Folder/generated, so the editor opens it read-only. Null when there's none.
    /// </summary>
    public string? GeneratedSourceFile(string documentPath)
    {
        lock (_gate)
        {
            foreach (var (pdb, reader) in ReadersWithPaths())
            {
                if (FindDocument(reader, documentPath) is not { } document || Embedded(reader, document) is not { } source)
                    continue;
                var parts = documentPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Select(p => p.Replace(':', '_'));
                var local = Path.Combine([DecompiledSources.Folder, "generated", Path.GetFileNameWithoutExtension(pdb), .. parts]);
                try
                {
                    if (!File.Exists(local) || File.ReadAllText(local) != source)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                        File.WriteAllText(local, source);
                    }
                    return local;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return null;
                }
            }
            return null;
        }
    }

    private IEnumerable<MetadataReader> Readers() => ReadersWithPaths().Select(r => r.Reader);

    /// <summary>The folder's portable PDBs, each read again only when it has been rebuilt.</summary>
    private IEnumerable<(string Pdb, MetadataReader Reader)> ReadersWithPaths()
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(_folder, "*.pdb");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (var pdb in files)
        {
            var written = File.GetLastWriteTimeUtc(pdb);
            if (!_pdbs.TryGetValue(pdb, out var entry) || entry.Written != written)
            {
                entry.Provider?.Dispose();
                entry = (written, Open(pdb));
                _pdbs[pdb] = entry;
            }
            if (entry.Provider is { } provider)
                yield return (pdb, provider.GetMetadataReader());
        }
    }

    private static MetadataReaderProvider? Open(string pdb)
    {
        try
        {
            var bytes = File.ReadAllBytes(pdb);   // not kept open: the next build must be able to replace it
            var provider = MetadataReaderProvider.FromPortablePdbImage(System.Collections.Immutable.ImmutableArray.Create(bytes));
            _ = provider.GetMetadataReader();     // throws for a Windows (non-portable) PDB
            return provider;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return null;
        }
    }

    private static DocumentHandle? FindDocument(MetadataReader reader, string path)
    {
        var full = Path.GetFullPath(path);
        foreach (var handle in reader.Documents)
        {
            var name = reader.GetString(reader.GetDocument(handle).Name);
            if (string.Equals(name, path, PathComparison) || string.Equals(name, full, PathComparison))
                return handle;
        }
        return null;
    }

    private static string? Embedded(MetadataReader reader, DocumentHandle document)
    {
        foreach (var handle in reader.GetCustomDebugInformation(document))
        {
            var information = reader.GetCustomDebugInformation(handle);
            if (reader.GetGuid(information.Kind) == EmbeddedSource)
                return DecompiledSources.Decode(reader.GetBlobBytes(information.Value));
        }
        return null;
    }
}
