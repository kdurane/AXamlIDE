using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Tests;

/// <summary>
/// Moving where not everything is in the solution's folder, or where the move can't be sure: only what's certain
/// changes, and the rest is left for the build to show.
/// </summary>
public sealed class NamespaceMoveCautionTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();

    public NamespaceMoveCautionTests()
    {
        // As a solution in App/ that lists ../Core/Core.csproj.
        _workspace.Write("App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        _workspace.Write("App/Views/LabelView.cs", """
            using Core.Functions;

            namespace App.Views;

            public class LabelView
            {
                void Draw() { Code128.Encode(""); ZplParser.Parse(""); }
            }
            """);
        _workspace.Write("Core/Core.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        _workspace.Write("Core/Functions/Code128.cs", """
            namespace Core.Functions;

            /// <summary>The class that draws Code 128.</summary>
            public static class Code128 { public static void Encode(string s) { } }
            """);
        _workspace.Write("Core/Functions/ZplParser.cs", """
            namespace Core.Functions;

            public static class ZplParser { public static void Parse(string s) { } }
            """);
        _workspace.Write("Core/ViewModels/PrintViewModel.cs", """
            using Core.Functions;

            namespace Core.ViewModels;

            public class PrintViewModel { void Print() => Code128.Encode(""); }
            """);
        Directory.CreateDirectory(_workspace.PathOf("Core/Functions/Barcodes"));
    }

    public void Dispose() => _workspace.Dispose();

    private Dictionary<string, NamespaceFileUpdate> Plan(string source, string target, params string[] roots)
        => NamespaceMove.Plan(_workspace.PathOf(source), _workspace.PathOf(target), [.. roots.Select(_workspace.PathOf)], new Dictionary<string, string>())
            .ToDictionary(update => Path.GetRelativePath(_workspace.Root, update.Path).Replace(Path.DirectorySeparatorChar, '/'));

    [Theory]
    [InlineData(true)]    // the solution's projects, as the explorer passes them
    [InlineData(false)]   // only the solution folder: the moved file's own project is still read
    public void A_namespace_with_types_left_in_it_keeps_its_usings(bool withCore)
    {
        var updates = withCore
            ? Plan("Core/Functions/Code128.cs", "Core/Functions/Barcodes", "App", "Core")
            : Plan("Core/Functions/Code128.cs", "Core/Functions/Barcodes", "App");

        Assert.Contains("namespace Core.Functions.Barcodes;", updates["Core/Functions/Barcodes/Code128.cs"].UpdatedText);

        var view = updates["App/Views/LabelView.cs"].UpdatedText;
        Assert.Contains("using Core.Functions;", view);            // ZplParser is still there
        Assert.Contains("using Core.Functions.Barcodes;", view);

        var viewModel = updates["Core/ViewModels/PrintViewModel.cs"].UpdatedText;
        Assert.Contains("using Core.Functions;", viewModel);
        Assert.Contains("using Core.Functions.Barcodes;", viewModel);

        // ZplParser doesn't use Code128, and a doc comment's "class that" isn't a type called "that".
        Assert.False(updates.ContainsKey("Core/Functions/ZplParser.cs"));
    }

    [Fact]
    public void Half_of_a_partial_class_is_skipped_and_says_so()
    {
        _workspace.Write("Core/Functions/ZplParser.Fonts.cs", """
            namespace Core.Functions;

            public static partial class ZplParser { }
            """);
        var updates = Plan("Core/Functions/ZplParser.Fonts.cs", "Core/Functions/Barcodes", "App", "Core");

        var skipped = updates["Core/Functions/Barcodes/ZplParser.Fonts.cs"];
        Assert.Equal(skipped.OriginalText, skipped.UpdatedText);
        Assert.Contains(skipped.Changes, change => change.StartsWith("skipped:", StringComparison.Ordinal));
        Assert.Single(updates);
    }

    [Fact]
    public void A_global_using_gets_a_global_using_for_the_new_namespace_beside_it()
    {
        _workspace.Write("App/GlobalUsings.cs", "global using Core.Functions;\n");
        var updates = Plan("Core/Functions/Code128.cs", "Core/Functions/Barcodes", "App", "Core");

        Assert.Equal("global using Core.Functions;\nglobal using Core.Functions.Barcodes;\n", updates["App/GlobalUsings.cs"].UpdatedText);
    }
}
