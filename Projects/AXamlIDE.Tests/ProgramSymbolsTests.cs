using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using System.Text;
using AXamlIDE.Services.Debugging;

namespace AXamlIDE.Tests;

public class ProgramSymbolsTests
{
    private static ProgramSymbols OwnSymbols() => new(typeof(ProgramSymbolsTests).Assembly.Location);

    [Fact]
    public void A_line_with_a_lambda_breaks_on_the_statement_not_the_lambda()
    {
        var (path, line) = Here(); var evens = new[] { 1, 2, 3 }.Where(x => x % 2 == 0).ToList();
        Assert.Single(evens);
        // The tuple declaration starts the line (column 9); the lambda's body starts much further along it.
        Assert.Equal(9, OwnSymbols().StatementColumn(path, line));
    }

    [Fact]
    public void A_line_a_lambda_body_starts_on_takes_the_lambda()
    {
        var (path, line) = Here();
        var doubled = new[] { 1, 2 }.Select(x =>
            x * 2).ToList();   // this line only has the lambda's body
        Assert.Equal(2, doubled.Count);
        Assert.Equal(13, OwnSymbols().StatementColumn(path, line + 2));
    }

    [Fact]
    public void A_line_without_code_or_a_file_without_symbols_has_no_column()
    {
        var (path, line) = Here();

        Assert.Null(OwnSymbols().StatementColumn(path, line + 1));
        Assert.Null(OwnSymbols().StatementColumn("/nowhere/NoSuchFile.cs", 1));
    }

    [Fact]
    public void Generated_code_that_isnt_on_disk_is_written_from_the_pdb()
    {
        var folder = Directory.CreateTempSubdirectory("axamlide-symbols-").FullName;
        try
        {
            var generatedPath = Path.Combine(folder, "obj", "Gen", "Vm.g.cs");
            const string source = "partial class Vm { public string Name { get; set; } }\n";
            File.WriteAllBytes(Path.Combine(folder, "App.pdb"), PdbWithEmbeddedSource(generatedPath, source));
            var symbols = new ProgramSymbols(Path.Combine(folder, "App.dll"));

            var local = symbols.GeneratedSourceFile(generatedPath);

            Assert.NotNull(local);
            Assert.Equal(source, File.ReadAllText(local));
            Assert.True(DecompiledSources.IsInside(local));   // read-only in the editor
            Assert.EndsWith(Path.Combine("obj", "Gen", "Vm.g.cs"), local);
            Assert.Null(symbols.GeneratedSourceFile(Path.Combine(folder, "Other.g.cs")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static (string Path, int Line) Here([CallerFilePath] string path = "", [CallerLineNumber] int line = 0) => (path, line);

    /// <summary>A portable PDB with one document, its source embedded uncompressed.</summary>
    private static byte[] PdbWithEmbeddedSource(string documentPath, string source)
    {
        var metadata = new MetadataBuilder();
        var document = metadata.AddDocument(
            metadata.GetOrAddDocumentName(documentPath),
            metadata.GetOrAddGuid(new Guid("3F5162F8-07C6-11D3-9053-00C04FA302A1")),   // C#
            default, default);
        var blob = new BlobBuilder();
        blob.WriteInt32(0);   // stored as it is
        blob.WriteBytes(Encoding.UTF8.GetBytes(source));
        metadata.AddCustomDebugInformation(document,
            metadata.GetOrAddGuid(new Guid("0E8A571B-6926-466E-B4AD-8AB04611F5FE")), metadata.GetOrAddBlob(blob));
        var pdb = new PortablePdbBuilder(metadata, ImmutableArray.Create(new int[MetadataTokens.TableCount]), default);
        var output = new BlobBuilder();
        pdb.Serialize(output);
        return output.ToArray();
    }
}
