using AXamlIDE.Services.Preview;

namespace AXamlIDE.Tests;

public sealed class PreviewHostCrashTests
{
    [Fact]
    public void A_crash_shows_the_exception_not_just_the_end_of_the_stack()
    {
        string[] output =
        [
            "Obtaining AppBuilder instance from NideaAvalonia.Program",
            "Unhandled exception. Avalonia.Markup.Xaml.XamlLoadException: No precompiled XAML found for NideaAvalonia.App",
            " ---> System.Exception: inner reason",
            "   --- End of inner exception stack trace ---",
            "   at Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(Object obj)",
            "   at NideaAvalonia.App.Initialize() in /src/App.axaml.cs:line 44",
            "   at Avalonia.AppBuilder.SetupUnsafe()",
            "   at Avalonia.AppBuilder.Setup()",
            "   at Avalonia.AppBuilder.SetupWithoutStarting()",
            "   at Avalonia.Designer.HostApp.Program.Main(String[] args)"
        ];

        var lines = PreviewHostCrash.Describe(134, output).Split(System.Environment.NewLine);

        Assert.Equal(
        [
            "The preview host crashed (exit code 134, an unhandled exception).",
            "Unhandled exception. Avalonia.Markup.Xaml.XamlLoadException: No precompiled XAML found for NideaAvalonia.App",
            " ---> System.Exception: inner reason",
            "   at Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(Object obj)",
            "   at NideaAvalonia.App.Initialize() in /src/App.axaml.cs:line 44",
            "   at Avalonia.AppBuilder.SetupUnsafe()",
            "   at Avalonia.AppBuilder.Setup()",
            "   ...",
            PreviewHostCrash.MissingCompiledXamlHint
        ], lines);
    }

    [Fact]
    public void Without_an_exception_the_last_lines_are_shown()
    {
        string[] output = ["one", "two"];

        Assert.Equal($"The preview host exited with code 1.{System.Environment.NewLine}one{System.Environment.NewLine}two",
            PreviewHostCrash.Describe(1, output));
        Assert.Equal("The preview host exited with code 1.", PreviewHostCrash.Describe(1, []));
    }
}
