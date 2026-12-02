using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Tests;

public sealed class CompletionMatchTests
{
    [Fact]
    public void The_start_of_the_name_ignoring_case()
        => Assert.Equal([(0, 5)], CompletionMatch.Spans("ConsoleKey", "conso"));

    [Fact]
    public void Anywhere_in_the_name()
        => Assert.Equal([(7, 3)], CompletionMatch.Spans("ConsoleKey", "key"));

    [Fact]
    public void The_starts_of_words()
        => Assert.Equal([(0, 1), (2, 1), (10, 1)], CompletionMatch.Spans("OnPropertyChanged", "opc"));

    [Fact]
    public void Neighbouring_word_starts_make_one_span()
        => Assert.Equal([(0, 3)], CompletionMatch.Spans("IOException", "ioe"));

    [Fact]
    public void After_an_underscore()
        => Assert.Equal([(0, 1), (4, 1)], CompletionMatch.Spans("max_value", "mv"));

    [Theory]
    [InlineData("ConsoleKey", "")]
    [InlineData("ConsoleKey", "xyz")]
    [InlineData("OnPropertyChanged", "opx")]
    public void Nothing_to_highlight(string label, string query)
        => Assert.Empty(CompletionMatch.Spans(label, query));
}
