using System;
using System.IO;
using AXamlIDE.Services.Workspace;
using Xunit;

namespace AXamlIDE.Tests;

public sealed class BuiltAssembliesTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "axbuilt-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_project))
            Directory.Delete(_project, true);
    }

    private string Write(string relativeFolder, DateTime writtenUtc)
    {
        var folder = Path.Combine(_project, relativeFolder);
        Directory.CreateDirectory(folder);
        var dll = Path.Combine(folder, "App.dll");
        File.WriteAllText(dll, "");
        File.SetLastWriteTimeUtc(dll, writtenUtc);
        return dll;
    }

    [Fact]
    public void NewerBuildForAnotherOsLosesToOneThatRunsHere()
    {
        var other = OperatingSystem.IsWindows() ? "linux-x64" : "win-x64";
        var portable = Write(Path.Combine("bin", "Debug", "net10.0"), DateTime.UtcNow.AddDays(-2));
        Write(Path.Combine("bin", "Release", "net10.0", other), DateTime.UtcNow);
        Write(Path.Combine("bin", "Release", "net10.0", other, "publish"), DateTime.UtcNow);

        Assert.Equal(portable, BuiltAssemblies.FindNewest(Path.Combine(_project, "App.csproj"), "App", null));
    }

    [Theory]
    [InlineData("bin/Release/net10.0/android-arm64/App.dll", true)]
    [InlineData("bin/Release/net10.0/App.dll", false)]
    [InlineData("win-tools/App/bin/Debug/net10.0/App.dll", false)]
    public void ForeignRuntimeFoldersAreSpotted(string path, bool expected)
        => Assert.Equal(expected, BuiltAssemblies.IsForOtherOs(path.Replace('/', Path.DirectorySeparatorChar)));
}
