using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Tests;

public sealed class TemplateCacheTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("axamlide-templates").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Two versions of Console App (C#), its F# one, and an item template that's left out.</summary>
    private const string Cache = """
        {
          "TemplateInfo": [
            {
              "Name": "Console App", "ShortNameList": ["console"], "GroupIdentity": "Microsoft.Common.Console",
              "Identity": "Console.CSharp.8", "Precedence": 10000, "Description": "Old description",
              "Classifications": ["Common", "Console"], "TagsCollection": { "language": "C#", "type": "project" },
              "HostData": "{\"symbolInfo\":{\"Framework\":{\"longName\":\"framework\"},\"UseProgramMain\":{\"longName\":\"use-program-main\"}}}",
              "Parameters": [
                { "Name": "Framework", "Type": "parameter", "DataType": "choice", "DefaultValue": "net8.0", "Choices": { "net8.0": {} } },
                { "Name": "UseProgramMain", "Type": "parameter", "DataType": "bool", "DefaultValue": "false",
                  "DisplayName": "Do not use _top-level statements", "Description": "Explicit Main" }
              ]
            },
            {
              "Name": "Console App", "ShortNameList": ["console"], "GroupIdentity": "Microsoft.Common.Console",
              "Identity": "Console.CSharp.11", "Precedence": 13000,
              "Description": "A project for creating a command-line application",
              "Classifications": ["Common", "Console", "Linux"], "TagsCollection": { "language": "C#", "type": "project" },
              "HostData": "{\"symbolInfo\":{\"Framework\":{\"longName\":\"framework\"},\"NativeAot\":{\"longName\":\"aot\"},\"Secret\":{\"isHidden\":\"true\"}}}",
              "Parameters": [
                { "Name": "name", "Type": "parameter", "DataType": "string" },
                { "Name": "skipRestore", "Type": "parameter", "DataType": "bool", "DefaultValue": "false" },
                { "Name": "Framework", "Type": "parameter", "DataType": "choice", "DefaultValue": "net11.0", "Choices": { "net11.0": {} } },
                { "Name": "NativeAot", "Type": "parameter", "DataType": "bool", "DefaultValue": "false", "DisplayName": "Enable _native AOT publish" },
                { "Name": "MVVMToolkit", "Type": "parameter", "DataType": "choice", "DefaultValue": "A",
                  "Choices": { "A": { "Description": "First" }, "B": { "DisplayName": "Bee" } } },
                { "Name": "Secret", "Type": "parameter", "DataType": "bool", "DefaultValue": "false" },
                { "Name": "ClientId", "Type": "parameter", "DataType": "string", "DefaultValue": "" }
              ]
            },
            {
              "Name": "Console App", "ShortNameList": ["console"], "GroupIdentity": "Microsoft.Common.Console",
              "Precedence": 13000, "Classifications": ["Common", "Console"], "TagsCollection": { "language": "F#", "type": "project" },
              "Parameters": []
            },
            {
              "Name": "Class", "ShortNameList": ["class"], "GroupIdentity": "Microsoft.Common.Class",
              "Classifications": ["Common"], "TagsCollection": { "language": "C#", "type": "item" }, "Parameters": []
            }
          ]
        }
        """;

    private static ProjectTemplate CSharpConsole()
        => TemplateCache.Parse(JsonDocument.Parse(Cache).RootElement).Single(template => template.Language == "C#");

    [Fact]
    public void One_template_per_language_named_by_its_newest_version()
    {
        var templates = TemplateCache.Parse(JsonDocument.Parse(Cache).RootElement);

        Assert.Equal(["C#", "F#"], templates.Select(template => template.Language).Order());
        var console = templates.Single(template => template.Language == "C#");
        Assert.Equal("A project for creating a command-line application", console.Description);
        Assert.Equal(["Linux"], console.Platforms);
        Assert.Equal(["Console"], console.ProjectTypes);   // "Common" says nothing
        Assert.Equal("Microsoft.Common.Console|C#", console.Key);
        Assert.Equal("Icon.Template.Console", console.IconKey);
    }

    [Fact]
    public void Frameworks_come_from_every_version_and_options_from_the_one_that_makes_it()
    {
        var console = CSharpConsole();

        Assert.Equal(["net11.0", "net8.0"], console.Frameworks);
        Assert.Equal("net11.0", console.DefaultFramework);

        var newest = console.VariantFor("net11.0")!;
        Assert.Equal(["NativeAot", "MVVMToolkit"], newest.Options.Select(option => option.Name));   // name, restore, hidden and string ones left out
        Assert.Equal("Enable native AOT publish", newest.Options[0].Label);
        Assert.Equal("--aot", newest.Options[0].CliName);
        Assert.Equal("MVVM toolkit", newest.Options[1].Label);
        Assert.Equal(["A", "Bee"], newest.Options[1].Choices.Select(choice => choice.Label));

        var old = console.VariantFor("net8.0")!;
        Assert.Equal("Do not use top-level statements", Assert.Single(old.Options).Label);
    }

    [Fact]
    public void Dotnet_new_gets_the_language_framework_and_changed_options_only()
    {
        var request = new NewProjectRequest(CSharpConsole(), "App", _root, "App", SolutionInProjectFolder: true)
        {
            Framework = "net11.0",
            Options = new System.Collections.Generic.Dictionary<string, string>
            {
                ["NativeAot"] = "true", ["MVVMToolkit"] = "A", ["UseProgramMain"] = "true"   // the last isn't in net11.0's version
            }
        };

        Assert.Equal(
            ["new", "console", "--name", "App", "--output", Path.Combine(_root, "App"), "--language", "C#", "--framework", "net11.0", "--aot", "true"],
            request.TemplateArguments());
        Assert.Contains("--use-program-main", (request with { Framework = "net8.0" }).TemplateArguments());
    }

    [Theory]
    [InlineData("net10.0", ".NET 10.0 (Long Term Support)")]
    [InlineData("net11.0", ".NET 11.0 (Standard Term Support)")]
    [InlineData("netstandard2.0", ".NET Standard 2.0")]
    [InlineData("net48", ".NET Framework 4.8")]
    [InlineData("net472", ".NET Framework 4.7.2")]
    public void Frameworks_are_shown_as_people_say_them(string moniker, string display)
        => Assert.Equal(display, FrameworkNames.Display(moniker, new DateTime(2026, 6, 1)));

    [Fact]
    public void Versions_past_their_end_of_support_say_so()
    {
        var christmas2026 = new DateTime(2026, 12, 25);
        Assert.Equal(".NET 8.0 (Out of support)", FrameworkNames.Display("net8.0", christmas2026));   // ended 10 November 2026
        Assert.Equal(".NET 9.0 (Out of support)", FrameworkNames.Display("net9.0", christmas2026));
        Assert.Equal(".NET 10.0 (Long Term Support)", FrameworkNames.Display("net10.0", christmas2026));
        Assert.Equal(".NET 11.0 (Standard Term Support)", FrameworkNames.Display("net11.0", christmas2026));
        Assert.Equal(".NET 8.0 (Long Term Support)", FrameworkNames.Display("net8.0", new DateTime(2026, 11, 1)));
    }

    [Fact]
    public void Frameworks_are_newest_first()
        => Assert.Equal(["net11.0", "net10.0", "net8.0", "netstandard2.1"],
            FrameworkNames.Ordered(["net8.0", "netstandard2.1", "net11.0", "net10.0", "net8.0"]));

    [Fact]
    public void History_keeps_the_latest_templates_first_and_the_framework()
    {
        var history = new NewProjectHistory(Path.Combine(_root, "new-project.json"));
        history.Used("a|C#", "net10.0");
        history.Used("b|C#", null);
        history.Used("a|C#", null);

        var memory = history.Load();
        Assert.Equal(["a|C#", "b|C#"], memory.RecentTemplates);
        Assert.Equal("net10.0", memory.Framework);
        Assert.Equal(NewProjectHistory.MaxRecent, Enumerable.Range(0, 10)
            .Aggregate((System.Collections.Generic.IReadOnlyList<string>)[], (list, i) => NewProjectHistory.Used(list, $"t{i}")).Count);
    }

    [Fact]
    public void Real_cache_reads_if_there_is_one()
    {
        // Whatever SDK this machine has: when its cache is there, it reads and Console App has frameworks.
        var folder = Path.GetDirectoryName(TemplateCache.PathFor("x"))!;
        var parent = Path.GetDirectoryName(folder)!;
        if (!Directory.Exists(parent))
            return;
        foreach (var cache in Directory.EnumerateFiles(parent, "templatecache.json", SearchOption.AllDirectories))
            if (TemplateCache.Read(cache) is { Count: > 0 } templates
                && templates.FirstOrDefault(template => template.ShortName == "console" && template.Language == "C#") is { } console)
                Assert.NotEmpty(console.Frameworks);
    }

    [Theory]
    [InlineData("MVVMToolkit", "MVVM toolkit")]
    [InlineData("AvaloniaVersion", "Avalonia version")]
    [InlineData("auth", "Auth")]
    public void Option_names_become_labels(string name, string label) => Assert.Equal(label, TemplateCache.Words(name));

    [Fact]
    public void Wpf_and_windows_forms_are_windows_only_but_cross_platform_apps_are_not()
    {
        Assert.True(new ProjectTemplate("WPF Application", "wpf", ["C#"], ["Common", "WPF"]).IsWindowsOnly);
        Assert.True(new ProjectTemplate("Windows Forms App", "winforms", ["C#"], ["Common", "WinForms"]).IsWindowsOnly);
        Assert.True(new ProjectTemplate("Something", "x", ["C#"], ["Desktop", "Windows"]).IsWindowsOnly);
        Assert.False(new ProjectTemplate("Avalonia .NET App", "avalonia.app", ["C#"], ["Desktop", "Avalonia", "Windows", "Linux", "macOS"]).IsWindowsOnly);
        Assert.False(new ProjectTemplate("Console App", "console", ["C#"], ["Common", "Console"]).IsWindowsOnly);
    }
}
