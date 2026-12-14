using System;
using System.IO;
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
}
