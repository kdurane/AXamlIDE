using AXamlIDE.CompletionEngine.Completion;
using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Tests;

public sealed class SymbolIconsTests
{
    [Theory]
    [InlineData(2, "Icon.Symbol.Method")]
    [InlineData(4, "Icon.Symbol.Method")]
    [InlineData(6, "Icon.Symbol.Variable")]
    [InlineData(7, "Icon.Symbol.Class")]
    [InlineData(10, "Icon.Symbol.Property")]
    [InlineData(14, "Icon.Symbol.Keyword")]
    [InlineData(22, "Icon.Symbol.Struct")]
    [InlineData(23, "Icon.Symbol.Event")]
    [InlineData(1, null)]
    [InlineData(99, null)]
    public void Lsp_kinds(int kind, string? expected) => Assert.Equal(expected, SymbolIcons.ForCompletionKind(kind));

    [Theory]
    [InlineData(5, "Icon.Symbol.Class")]
    [InlineData(6, "Icon.Symbol.Method")]
    [InlineData(9, "Icon.Symbol.Method")]
    [InlineData(7, "Icon.Symbol.Property")]
    [InlineData(11, "Icon.Symbol.Interface")]
    [InlineData(23, "Icon.Symbol.Struct")]
    [InlineData(1, null)]
    public void Symbol_kinds(int kind, string? expected) => Assert.Equal(expected, SymbolIcons.ForSymbolKind(kind));

    [Theory]
    [InlineData(CompletionKind.Class, "Icon.Symbol.Class")]
    [InlineData(CompletionKind.Class | CompletionKind.Enum, "Icon.Symbol.Class")]
    [InlineData(CompletionKind.AttachedProperty, "Icon.Symbol.Property")]
    [InlineData(CompletionKind.DataProperty, "Icon.Symbol.Property")]
    [InlineData(CompletionKind.Enum, "Icon.Symbol.EnumMember")]
    [InlineData(CompletionKind.AttachedEvent, "Icon.Symbol.Event")]
    [InlineData(CompletionKind.Namespace, "Icon.Symbol.Namespace")]
    [InlineData(CompletionKind.None, null)]
    public void Xaml_kinds(CompletionKind kind, string? expected) => Assert.Equal(expected, SymbolIcons.ForXamlKind(kind));
}
