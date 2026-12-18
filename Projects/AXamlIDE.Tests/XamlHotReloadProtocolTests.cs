using System;
using System.IO;
using System.Text;
using AXamlIDE.Services.Preview;

namespace AXamlIDE.Tests;

public sealed class XamlHotReloadProtocolTests
{
    private static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void The_request_carries_the_path_inside_the_project_and_the_text()
    {
        var root = Directory.CreateTempSubdirectory("hotreload").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "App", "Views"));
            File.WriteAllText(Path.Combine(root, "App", "App.csproj"), "<Project />");
            var file = Path.Combine(root, "App", "Views", "Main View.axaml");

            Assert.Equal("Views/Main View.axaml", XamlHotReloadProtocol.PathInProject(file));
            var parts = XamlHotReloadProtocol.Request(file, "<UserControl />").Split(' ');
            Assert.Equal(["reload", B64("Views/Main View.axaml"), B64("<UserControl />")], parts);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void The_text_before_the_save_goes_along_only_when_it_differs()
    {
        Assert.Equal(4, XamlHotReloadProtocol.Request("/x/A.axaml", "<B />", "<A />").Split(' ').Length);
        Assert.Equal(3, XamlHotReloadProtocol.Request("/x/A.axaml", "<A />", "<A />").Split(' ').Length);
        Assert.Equal(3, XamlHotReloadProtocol.Request("/x/A.axaml", "<A />", null).Split(' ').Length);
    }

    [Theory]
    [InlineData("ok 1", "XAML Hot Reload: A.axaml updated.")]
    [InlineData("ok 3", "XAML Hot Reload: A.axaml updated (3 on screen).")]
    [InlineData("ok 0", "XAML Hot Reload: A.axaml isn't on screen; it's used the next time it's shown.")]
    [InlineData(null, "XAML Hot Reload: the app didn't answer (paused at a breakpoint, or its window isn't up yet).")]
    public void Answers_become_a_status_line(string? answer, string expected)
        => Assert.Equal(expected, XamlHotReloadProtocol.Describe("A.axaml", answer));

    [Fact]
    public void An_error_gives_its_line_and_first_line_of_message()
        => Assert.Equal(
            "XAML Hot Reload: A.axaml line 4, column 16: Unable to resolve 'X'. (the app is unchanged)",
            XamlHotReloadProtocol.Describe("A.axaml", "error 4 16 " + B64("Unable to resolve 'X'.\nmore detail")));

    [Fact]
    public void A_skip_gives_its_reason()
        => Assert.Equal(
            "XAML Hot Reload: App.axaml: App.axaml isn't hot reloaded yet: run the app again.",
            XamlHotReloadProtocol.Describe("App.axaml", "skip " + B64("App.axaml isn't hot reloaded yet: run the app again.")));
}
