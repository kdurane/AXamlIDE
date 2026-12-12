using System.Collections.Generic;
using AXamlIDE.RoslynExtension;
using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Tests;

public sealed class UnusedSymbolFindingsTests
{
    private static UnusedSymbol Symbol(string name, string kind = "property", string? type = "OrdersViewModel")
        => new(name, kind, "public", type, new ExtensionRange(new ExtensionPosition(4, 18), new ExtensionPosition(4, 18 + name.Length)));

    [Fact]
    public void Xaml_words_are_the_identifier_runs()
    {
        var words = new HashSet<string>();
        UnusedSymbolFindings.AddWords("""<TextBlock Text="{Binding Customer.Name}" x:Class="Contoso.Views.OrdersView" />""", words);
        Assert.Contains("Customer", words);
        Assert.Contains("Name", words);
        Assert.Contains("OrdersView", words);
        Assert.DoesNotContain("Customer.Name", words);
    }

    [Fact]
    public void Names_xaml_uses_are_dropped()
    {
        var response = new UnusedSymbolsResponse(
        [
            new UnusedSymbolFile("/src/OrdersViewModel.cs", [Symbol("Total"), Symbol("Recalculate", "method")]),
            new UnusedSymbolFile("/src/Bound.cs", [Symbol("Title")])
        ], 2, 10);

        var files = UnusedSymbolFindings.ToDiagnostics(response, new HashSet<string> { "Total", "Title" });

        var only = Assert.Single(files);
        Assert.Equal("/src/OrdersViewModel.cs", only.Key);
        var diagnostic = Assert.Single(only.Value);
        Assert.Equal("AX0001: Public method 'OrdersViewModel.Recalculate' is never used in the solution.", diagnostic.Message);   // the code first, as ParseDiagnostic does for all
        Assert.Equal(LspDiagnosticSeverity.Information, diagnostic.Severity);
        Assert.Equal(UnusedSymbolFindings.Code, LspHelpers.DiagnosticCode(diagnostic.Raw));
        Assert.Equal((4, 18), (diagnostic.StartLine, diagnostic.StartChar));
    }

    [Theory]
    [InlineData("SetCommandId", true)]     // shell:KeyMap.CommandId="..." in XAML
    [InlineData("GetCommandId", true)]
    [InlineData("CommandIdProperty", true)]
    [InlineData("CommandId", true)]
    [InlineData("Settle", false)]          // "Set" + "tle": not a word XAML has
    [InlineData("ResetCommandId", false)]
    public void Avalonia_property_parts_count_as_xaml_uses(string name, bool used)
        => Assert.Equal(used, UnusedSymbolFindings.IsUsedByXaml(name, new HashSet<string> { "KeyMap", "CommandId" }));

    [Fact]
    public void A_type_is_named_without_a_container()
        => Assert.Equal("Internal class 'LegacyImporter' is never used in the solution.",
            UnusedSymbolFindings.MessageFor(Symbol("LegacyImporter", "class", null) with { Accessibility = "internal" }));
}
