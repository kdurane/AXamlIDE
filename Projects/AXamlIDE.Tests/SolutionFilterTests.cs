using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Tests;

public sealed class SolutionFilterTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void Create_ListsProjectsRelativeToTheSolution()
    {
        var solution = _workspace.Write("All.sln", "");
        var app = _workspace.Write("src/App/App.csproj", "");

        using var json = JsonDocument.Parse(SolutionFilter.Create(solution, [app]));

        var root = json.RootElement.GetProperty("solution");
        Assert.Equal(solution, root.GetProperty("path").GetString());
        Assert.Equal(Path.Combine("src", "App", "App.csproj"), root.GetProperty("projects").EnumerateArray().Single().GetString());
    }
}
