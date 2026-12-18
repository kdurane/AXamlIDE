using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Tests;

public sealed class SolutionEditorTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task RemoveProject_TakesItOutOfTheSolutionAndLeavesItsFiles()
    {
        const string sdkProject = """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""";
        _workspace.Write("A/A.csproj", sdkProject);
        var b = _workspace.Write("B/B.csproj", sdkProject);
        var solution = _workspace.Write("S.slnx", """<Solution><Project Path="A/A.csproj" /><Project Path="B/B.csproj" /></Solution>""");

        Assert.Null(await SolutionEditor.RemoveProjectAsync(solution, b));

        var text = await File.ReadAllTextAsync(solution);
        Assert.Contains("A/A.csproj", text);
        Assert.DoesNotContain("B.csproj", text);
        Assert.True(File.Exists(b));
    }

    [Fact]
    public async Task MigrateToSlnx_WritesTheSameProjectsBesideTheSlnAndKeepsIt()
    {
        _workspace.Write("src/App/App.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        var solution = _workspace.Write("App.sln", """

            Microsoft Visual Studio Solution File, Format Version 12.00
            # Visual Studio Version 17
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "App", "src\App\App.csproj", "{6354CECC-C282-4E44-B111-AE8E90675C7F}"
            EndProject
            Global
            EndGlobal
            """);

        Assert.Null(await SolutionEditor.MigrateToSlnxAsync(solution));

        var slnx = SolutionEditor.SlnxPathFor(solution);
        Assert.Contains("src/App/App.csproj", await File.ReadAllTextAsync(slnx));
        Assert.True(File.Exists(solution));
        Assert.Equal("App.slnx already exists.", await SolutionEditor.MigrateToSlnxAsync(solution));
    }

    [Fact]
    public void MoveCompanionFiles_RenamesRiderSettingsUnlessTheNewNameIsTaken()
    {
        var solution = _workspace.Write("App.sln", "");
        _workspace.Write("App.sln.DotSettings.user", "mine");
        _workspace.Write("App.sln.DotSettings", "shared");
        _workspace.Write("App.slnx.DotSettings", "already there");
        var slnx = Path.ChangeExtension(solution, ".slnx");

        var moved = SolutionEditor.MoveCompanionFiles(solution, slnx);

        Assert.Equal([slnx + ".DotSettings.user"], moved);
        Assert.Equal("mine", File.ReadAllText(slnx + ".DotSettings.user"));
        Assert.Equal("already there", File.ReadAllText(slnx + ".DotSettings"));
        Assert.True(File.Exists(solution + ".DotSettings"));
    }

    [Fact]
    public void RecentRenamed_KeepsThePinAndPlace()
    {
        var now = DateTime.Now;
        RecentWorkspace[] items = [new("/a/App.sln", now, Pinned: true), new("/b/Other.sln", now.AddDays(-1))];

        var renamed = RecentWorkspaces.Renamed(items, "/a/App.sln", "/a/App.slnx");

        Assert.Equal(["/a/App.slnx", "/b/Other.sln"], renamed.Select(item => item.Path));
        Assert.True(renamed[0].Pinned);
    }
}
