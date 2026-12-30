using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AXamlIDE.Models;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Tests;

public sealed class SolutionLoaderTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();
    private readonly MsBuildHostClient _host = new(ProjectItemPropertiesTests.HostPath());

    public void Dispose()
    {
        _host.Dispose();
        _workspace.Dispose();
    }

    [Fact]
    public void LoadSolution_FindsProjectsWrittenWithWindowsSeparators()
    {
        const string sdkProject = """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""";
        var app = _workspace.Write("App/App.csproj", sdkProject);
        var lib = _workspace.Write("src/Lib/Lib.csproj", sdkProject);
        var solution = _workspace.Write("Multi.sln", """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "App", "App\App.csproj", "{603B47C3-D7E3-455A-836B-FF07F68449C3}"
            EndProject
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Lib", "src\Lib\Lib.csproj", "{07EE40E9-5D90-4D41-B169-4F99876FE6C7}"
            EndProject
            """);

        var root = SolutionLoader.LoadSolution(solution, _host);
        root.Populate();

        var projects = root.Children.Where(node => node.Kind == NodeKind.Project).Select(node => node.FullPath).ToList();
        Assert.Equal([app, lib], projects.Order().ToList());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadSolution_ShowsListedAndLooseFilesAsSolutionItems(bool slnx)
    {
        _workspace.Write("App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><None Include="../README.md" /></ItemGroup>
            </Project>
            """);
        foreach (var file in new[] { ".editorconfig", ".gitignore", "README.md", "docs/guide.md", "docs/unlisted.md", ".idea/x.xml", "Multi.sln.DotSettings.user" })
            _workspace.Write(file, "");
        var solution = slnx
            ? _workspace.Write("Multi.slnx", """
                <Solution>
                  <Folder Name="/Docs/"><File Path="docs/guide.md" /><File Path=".editorconfig" /><File Path="gone.md" /></Folder>
                  <Project Path="App/App.csproj" />
                </Solution>
                """)
            : _workspace.Write("Multi.sln", """
                Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "Docs", "Docs", "{603B47C3-D7E3-455A-836B-FF07F68449C4}"
                	ProjectSection(SolutionItems) = preProject
                		docs\guide.md = docs\guide.md
                		.editorconfig = .editorconfig
                		gone.md = gone.md
                	EndProjectSection
                EndProject
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "App", "App\App.csproj", "{603B47C3-D7E3-455A-836B-FF07F68449C3}"
                EndProject
                """);

        var root = SolutionLoader.LoadSolution(solution, _host);
        root.Populate();

        Assert.Equal([NodeKind.SolutionItems, NodeKind.Project], root.Children.Select(node => node.Kind));
        Assert.Equal([".editorconfig", ".gitignore", "guide.md", "README.md"], root.Children[0].Children.Select(node => node.Name));
    }

    [Fact]
    public void LoadSolution_ShowsTheGitHubFolderInSolutionItems()
    {
        _workspace.Write(".github/workflows/build.yml", "");
        _workspace.Write(".github/workflows/release.yml", "");
        _workspace.Write(".vscode/settings.json", "");
        _workspace.Write("README.md", "");
        var solution = _workspace.Write("One.slnx",
            """<Solution><Folder Name="/Build/"><File Path=".github/workflows/build.yml" /></Folder></Solution>""");

        var root = SolutionLoader.LoadSolution(solution, _host);
        root.Populate();

        var items = Assert.Single(root.Children);
        Assert.Equal([".github", "README.md"], items.Children.Select(node => node.Name));   // the listed build.yml isn't repeated
        var gitHub = items.Children[0];
        Assert.False(gitHub.IsExpanded);
        gitHub.Populate();
        var workflows = Assert.Single(gitHub.Children);
        workflows.Populate();
        Assert.Equal(["build.yml", "release.yml"], workflows.Children.Select(node => node.Name));
    }

    [Fact]
    public void LoadSolution_LeavesFilesAProjectBesideItShowsToTheProject()
    {
        _workspace.Write("App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><None Remove="left-out.txt" /></ItemGroup>
            </Project>
            """);
        _workspace.Write(".editorconfig", "");
        _workspace.Write("left-out.txt", "");
        var solution = _workspace.Write("One.slnx", """<Solution><Project Path="App.csproj" /></Solution>""");

        var root = SolutionLoader.LoadSolution(solution, _host);
        root.Populate();
        root.Children[1].Populate();

        Assert.Equal("left-out.txt", Assert.Single(root.Children[0].Children).Name);
        Assert.Contains(root.Children[1].Children, node => node.Name == ".editorconfig");
    }

    [Fact]
    public void CreateDirectory_ShowsDotFilesButNotGitsFolder()
    {
        var file = _workspace.Write(".gitignore", "");
        _workspace.Write(".git/config", "");
        _workspace.Write(".github/ci.yml", "");

        var root = ProjectTreeNode.CreateDirectory(Path.GetDirectoryName(file)!);
        root.Populate();

        Assert.Equal([".github", ".gitignore"], root.Children.Select(node => node.Name));
    }

    [Fact]
    public void LoadSolution_ShowsUnloadedProjectsEmptyAndDoesNotFollowTheirReferences()
    {
        const string sdkProject = """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""";
        _workspace.Write("Lib/Lib.csproj", sdkProject);
        var app = _workspace.Write("App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Lib/Lib.csproj" /></ItemGroup>
            </Project>
            """);
        var solution = _workspace.Write("One.slnx", """<Solution><Project Path="App/App.csproj" /></Solution>""");

        var root = SolutionLoader.LoadSolution(solution, _host, new HashSet<string> { app });
        root.Populate();

        var project = Assert.Single(root.Children);   // Lib isn't pulled in through the unloaded App
        Assert.True(project.IsUnloaded);
        Assert.Equal(app, project.FullPath);
        Assert.Empty(project.Children);
        Assert.False(project.NeedsPopulating);
    }

    [Fact]
    public void LoadProjectItems_ShowsDependenciesAndEmptyFolderItems()
    {
        _workspace.Write("Lib/Lib.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        var app = _workspace.Write("App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../Lib/Lib.csproj" />
                <Folder Include="Assets/" />
              </ItemGroup>
            </Project>
            """);
        _workspace.Write("App/Program.cs", "class Program { }");
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(app)!, "Assets"));

        var items = SolutionLoader.LoadProjectItems(_host, app).ToList();

        var dependencies = items[0];
        Assert.Equal("Dependencies", dependencies.Name);
        Assert.Equal(NodeKind.Dependency, dependencies.Kind);
        var projects = Assert.Single(dependencies.Children, node => node.Name == "Projects");
        Assert.Equal("Lib", Assert.Single(projects.Children).Name);
        var frameworks = Assert.Single(dependencies.Children, node => node.Name == "Frameworks");
        Assert.Contains(frameworks.Children, node => node.Name == "Microsoft.NETCore.App");

        Assert.Contains(items, node => node is { Kind: NodeKind.Folder, Name: "Assets" });
        Assert.Contains(items, node => node is { Kind: NodeKind.File, Name: "Program.cs" });
    }

    [Fact]
    public void LoadProjectItems_SeesAFileAddedOnDiskOnceTheProjectIsForgotten()
    {
        var app = _workspace.Write("App/App.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        _workspace.Write("App/Program.cs", "class Program { }");
        _ = SolutionLoader.LoadProjectItems(_host, app).ToList();

        // Written by something else (Claude, a terminal): the project file isn't touched, so the remembered
        // evaluation still looks current until the explorer forgets it.
        _workspace.Write("App/Added.cs", "class Added { }");
        _host.Forget(app);
        var items = SolutionLoader.LoadProjectItems(_host, app).ToList();

        Assert.Contains(items, node => node is { Kind: NodeKind.File, Name: "Added.cs" });
    }
}
