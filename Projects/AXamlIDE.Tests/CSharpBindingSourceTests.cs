using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Xaml;
using Xunit;

namespace AXamlIDE.Tests;

public sealed class CSharpBindingSourceTests
{
    private const string Code = """
        namespace Sample.ViewModels;

        public partial class MainViewModel : ViewModelBase
        {
            public string Title { get; set; } = "";

            [ObservableProperty]
            private string _userName = "";

            private int _count;

            public void Save() { }

            [RelayCommand]
            private Task LoadAsync() => Task.CompletedTask;

            public sealed class Row
            {
                public int Index { get; set; }
            }
        }
        """;

    // As roslyn-language-server's documentSymbol gives them (checked 2026-12-11): the namespace is a symbol, members
    // carry their type in the name, and a field's range starts at its name (after the attributes and type).
    private static readonly LspDocumentSymbol[] Symbols =
    [
        new("Sample.ViewModels", LspSymbolKind.Namespace, new LspRange(0, 0, 21, 1), new LspRange(0, 10, 0, 27)),
        new("MainViewModel", LspSymbolKind.Class, new LspRange(2, 0, 21, 1), new LspRange(2, 21, 2, 34)),
        new("Title : string", LspSymbolKind.Property, new LspRange(4, 4, 4, 43), new LspRange(4, 18, 4, 23)),
        new("_userName : string", LspSymbolKind.Field, new LspRange(7, 19, 7, 28), new LspRange(7, 19, 7, 28)),
        new("_count : int", LspSymbolKind.Field, new LspRange(9, 16, 9, 22), new LspRange(9, 16, 9, 22)),
        new("Save() : void", LspSymbolKind.Method, new LspRange(11, 4, 11, 27), new LspRange(11, 16, 11, 20)),
        new("LoadAsync() : Task", LspSymbolKind.Method, new LspRange(13, 4, 14, 52), new LspRange(14, 17, 14, 26)),
        new("Row", LspSymbolKind.Class, new LspRange(16, 4, 19, 5), new LspRange(16, 24, 16, 27)),
        new("Index : int", LspSymbolKind.Property, new LspRange(18, 8, 18, 40), new LspRange(18, 19, 18, 24)),
    ];

    private static CSharpBindingSource? At(int line, int character)
        => CSharpBindingSource.At(Code, Symbols, new LspRange(line, character, line, character));

    [Fact]
    public void A_property_and_its_class()
    {
        var source = At(4, 18)!;
        Assert.Equal("Title", source.Property);
        Assert.True(source.IsDeclaredBy("Sample.ViewModels.MainViewModel"));
        Assert.False(source.IsDeclaredBy("Sample.ViewModels.OtherViewModel"));
    }

    [Fact]
    public void An_observable_property_field_gives_the_generated_property()
        => Assert.Equal("UserName", At(7, 19)!.Property);

    [Fact]
    public void A_plain_field_or_a_method_isnt_bindable()
    {
        Assert.Null(At(9, 16));
        Assert.Null(At(11, 16));
    }

    [Fact]
    public void A_nested_class_matches_its_metadata_name()
    {
        var source = At(18, 19)!;
        Assert.True(source.IsDeclaredBy("Sample.ViewModels.MainViewModel+Row"));
        Assert.True(source.IsDeclaredBy("Sample.ViewModels.MainViewModel/Row"));
    }

    [Fact]
    public void A_relay_command_method_gives_its_command()
        => Assert.Equal("LoadCommand", At(14, 17)!.Property);

    [Theory]
    [InlineData("Save", "SaveCommand")]
    [InlineData("SaveAsync", "SaveCommand")]
    public void Generated_command_names(string method, string command)
        => Assert.Equal(command, CSharpBindingSource.GeneratedCommandName(method));

    [Theory]
    [InlineData("_userName", "UserName")]
    [InlineData("m_userName", "UserName")]
    [InlineData("userName", "UserName")]
    public void Generated_property_names(string field, string property)
        => Assert.Equal(property, CSharpBindingSource.GeneratedPropertyName(field));

    [Fact]
    public void Generic_metadata_names_lose_their_arity()
        => Assert.Equal("Sample.Page.Item", CSharpBindingSource.NormalizeMetadataName("Sample.Page`1+Item"));
}
