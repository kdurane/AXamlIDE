using System;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Tests;

public sealed class TypeFileRenameTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("/src/Foo.cs", "Foo")]
    [InlineData("/src/MainWindow.axaml.cs", "MainWindow")]
    [InlineData("/src/MainWindow.axaml", "MainWindow")]
    [InlineData("/src/notes.md", null)]
    [InlineData("/src/.cs", null)]
    public void TypeNameOf_strips_the_code_extensions(string path, string? expected)
        => Assert.Equal(expected, TypeFileRename.TypeNameOf(path));

    [Theory]
    [InlineData("/src/Foo.cs", "Bar", "Bar.cs")]
    [InlineData("/src/MainWindow.axaml.cs", "Shell", "Shell.axaml.cs")]
    [InlineData("/src/MainWindow.axaml", "Shell", "Shell.axaml")]
    public void RenamedFileName_keeps_the_extensions(string path, string newName, string expected)
        => Assert.Equal(expected, TypeFileRename.RenamedFileName(path, newName));

    [Fact]
    public void A_code_behind_is_renamed_through_its_axaml()
    {
        var axaml = _workspace.Write("Views/MainWindow.axaml", "<Window />");
        var codeBehind = _workspace.Write("Views/MainWindow.axaml.cs", "");
        var plain = _workspace.Write("Models/Item.cs", "");
        var orphan = _workspace.Write("Views/Lost.axaml.cs", "");

        Assert.Equal(axaml, TypeFileRename.FileToRename(codeBehind));
        Assert.Equal(plain, TypeFileRename.FileToRename(plain));
        Assert.Equal(orphan, TypeFileRename.FileToRename(orphan));
        Assert.Equal(codeBehind, TypeFileRename.CodeFileOf(axaml));
        Assert.Null(TypeFileRename.CodeFileOf(_workspace.Write("Views/Style.axaml", "<Styles />")));
    }

    [Theory]
    [InlineData("Foo", true)]
    [InlineData("_foo2", true)]
    [InlineData("2Foo", false)]
    [InlineData("Foo.Bar", false)]
    [InlineData("Foo Bar", false)]
    [InlineData("", false)]
    public void IsIdentifier(string name, bool expected) => Assert.Equal(expected, TypeFileRename.IsIdentifier(name));

    [Fact]
    public void FindType_matches_types_only_and_ignores_type_parameters()
    {
        var range = new LspRange(0, 0, 0, 0);
        LspDocumentSymbol[] symbols =
        [
            new("Foo", LspSymbolKind.Method, range, range),
            new("Sample.Foo<T>", LspSymbolKind.Class, range, new LspRange(3, 13, 3, 16)),
        ];

        Assert.Equal(new LspRange(3, 13, 3, 16), TypeFileRename.FindType(symbols, "Foo")?.SelectionRange);
        Assert.Null(TypeFileRename.FindType(symbols, "Fo"));
        Assert.Null(TypeFileRename.FindType([symbols[0]], "Foo"));
    }

    [Fact]
    public void XClassEdit_renames_the_last_part_only()
    {
        const string text = """<Window x:Class="App.Views.MainWindow" />""";

        var edit = TypeFileRename.XClassEdit(text, "MainWindow", "Shell");

        Assert.NotNull(edit);
        var (start, length, newText) = edit.Value;
        Assert.Equal("""<Window x:Class="App.Views.Shell" />""", text[..start] + newText + text[(start + length)..]);
        Assert.Null(TypeFileRename.XClassEdit(text, "Window", "Shell"));
        Assert.Null(TypeFileRename.XClassEdit("<Styles />", "MainWindow", "Shell"));
    }

    [Fact]
    public void XClassLspEdit_counts_lines_and_characters_from_zero()
    {
        const string text = "<Window xmlns=\"https://github.com/avaloniaui\"\n        x:Class=\"App.Views.MainWindow\" />";

        var edit = TypeFileRename.XClassLspEdit(text, "MainWindow", "Shell");

        Assert.Equal((new LspRange(1, 27, 1, 37), "Shell"), edit);
        Assert.Null(TypeFileRename.XClassLspEdit(text, "Window", "Shell"));
    }
}
