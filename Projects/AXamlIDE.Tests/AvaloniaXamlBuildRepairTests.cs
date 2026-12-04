using System;
using System.IO;
using AXamlIDE.Services.Running;

namespace AXamlIDE.Tests;

public sealed class AvaloniaXamlBuildRepairTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("axamlide-xamlrepair").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void A_XAML_error_names_its_project_without_the_target_framework()
    {
        var diagnostic = BuildOutputParser.TryParseLine(
            "/src/App/Views/A.axaml(15,29,15,29): Avalonia error AVLN2000: Unable to resolve property 'WindowTitle'. [/src/App/App.csproj::TargetFramework=net8.0]");

        Assert.NotNull(diagnostic);
        Assert.True(AvaloniaXamlBuildRepair.IsXamlCompileError(diagnostic));
        Assert.Equal("/src/App/App.csproj", AvaloniaXamlBuildRepair.ProjectOf(diagnostic));
    }

    [Fact]
    public void The_assembly_this_build_compiled_is_deleted_and_older_outputs_are_left()
    {
        var project = Path.Combine(_root, "App.csproj");
        File.WriteAllText(project, "<Project />");
        var started = DateTime.UtcNow;
        var built = Output("obj/Debug/net8.0", markerAge: TimeSpan.Zero, assemblyAge: TimeSpan.Zero);
        var untouched = Output("obj/Release/net8.0", markerAge: TimeSpan.FromHours(1), assemblyAge: TimeSpan.FromHours(1));

        var deleted = AvaloniaXamlBuildRepair.ForgetUncompiledAssemblies(project, started.AddSeconds(-1));

        Assert.Equal([built], deleted);
        Assert.False(File.Exists(built));
        Assert.True(File.Exists(untouched));
    }

    /// <summary>An obj output folder with Avalonia's marker and an assembly, written this long ago.</summary>
    private string Output(string folder, TimeSpan markerAge, TimeSpan assemblyAge)
    {
        var output = Path.Combine(_root, folder);
        var marker = Path.Combine(output, "Avalonia", "references");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, "");
        File.SetLastWriteTimeUtc(marker, DateTime.UtcNow - markerAge);
        var assembly = Path.Combine(output, "App.dll");
        File.WriteAllText(assembly, "");
        File.SetLastWriteTimeUtc(assembly, DateTime.UtcNow - assemblyAge);
        return assembly;
    }
}
