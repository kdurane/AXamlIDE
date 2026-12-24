using System.IO;
using System.Linq;
using AXamlIDE.Services.Running;

namespace AXamlIDE.Tests;

public sealed class LaunchProfilesTests
{
    [Fact]
    public void Parse_ReadsProfilesInOrder()
    {
        const string json = """
            {
              // comments and trailing commas are allowed, as VS writes them
              "profiles": {
                "NideaMrpService": {
                  "commandName": "Project",
                  "commandLineArgs": "--port 5000 \"two words\"",
                  "workingDirectory": "data",
                  "environmentVariables": { "DOTNET_ENVIRONMENT": "Development" },
                  "applicationUrl": "https://localhost:7169;http://localhost:5235",
                },
                "WSL": { "commandName": "WSL2", "distributionName": "" },
                "Windows Machine": { "commandName": "MsixPackage" }
              },
              "$schema": "http://json.schemastore.org/launchsettings.json"
            }
            """;

        var profiles = LaunchProfiles.Parse(json);

        Assert.Equal(["NideaMrpService", "WSL", "Windows Machine"], profiles.Select(p => p.Name));
        Assert.Equal([true, false, false], profiles.Select(p => p.CanRun));
        var first = profiles[0];
        Assert.Equal(["--port", "5000", "two words"], first.Arguments);
        Assert.Equal("Development", first.Environment()["DOTNET_ENVIRONMENT"]);
        Assert.Equal("https://localhost:7169;http://localhost:5235", first.Environment()["ASPNETCORE_URLS"]);
        Assert.Equal(Path.GetFullPath("/proj/data"), first.WorkingDirectoryOr("/proj", "/fallback"));
        Assert.Equal("/fallback", profiles[1].WorkingDirectoryOr("/proj", "/fallback"));
    }

    [Fact]
    public void Environment_KeepsTheProfilesOwnUrls()
    {
        var profile = LaunchProfiles.Parse("""
            { "profiles": { "Web": { "applicationUrl": "http://a", "environmentVariables": { "ASPNETCORE_URLS": "http://b" } } } }
            """)[0];

        Assert.Equal("Project", profile.CommandName);   // no commandName: a project profile
        Assert.Equal("http://b", profile.Environment()["ASPNETCORE_URLS"]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{ \"profiles\": [] }")]
    [InlineData("{}")]
    public void Parse_OtherTextHasNoProfiles(string json) => Assert.Empty(LaunchProfiles.Parse(json));

    [Theory]
    [InlineData("", new string[0])]
    [InlineData("  a   b ", new[] { "a", "b" })]
    [InlineData("\"a b\" c", new[] { "a b", "c" })]
    [InlineData("--name=\"x y\"", new[] { "--name=x y" })]
    [InlineData("say \\\"hi\\\"", new[] { "say", "\"hi\"" })]
    [InlineData("a \"\" b", new[] { "a", "", "b" })]
    public void SplitArguments_SplitsLikeACommandLine(string line, string[] expected)
        => Assert.Equal(expected, LaunchProfiles.SplitArguments(line));
}
