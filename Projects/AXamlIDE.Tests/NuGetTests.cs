using System.Linq;
using System.Text.Json;
using AXamlIDE.Services.NuGet;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Tests;

public sealed class NuGetVersionTests
{
    [Theory]
    [InlineData("1.0.0", "1.0.1")]
    [InlineData("1.0.0-alpha", "1.0.0")]                 // a release is newer than its prereleases
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1")]         // more labels = newer
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta")]    // numbers sort below text
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11")]        // numeric labels compare as numbers
    [InlineData("1.0.0-rc.1", "1.0.0")]
    [InlineData("11.1.0.9782", "11.1.0.9783")]           // a fourth number
    [InlineData("2.9", "10.0")]
    public void Orders_like_NuGet(string older, string newer)
    {
        var a = NuGetVersion.TryParse(older)!;
        var b = NuGetVersion.TryParse(newer)!;
        Assert.True(a < b, $"{older} < {newer}");
        Assert.True(b > a);
    }

    [Fact]
    public void Ignores_build_metadata_and_trailing_zeros()
    {
        Assert.Equal(NuGetVersion.TryParse("1.0.0+build.5"), NuGetVersion.TryParse("1.0.0"));
        Assert.Equal(NuGetVersion.TryParse("1.0"), NuGetVersion.TryParse("1.0.0.0"));
        Assert.Equal("1.0.0+build.5", NuGetVersion.TryParse("1.0.0+build.5")!.Original);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.x")]
    [InlineData("1.0.0-")]
    [InlineData("[1.0,2.0)")]
    public void Rejects_what_isnt_a_version(string text) => Assert.Null(NuGetVersion.TryParse(text));

    [Fact]
    public void Equality_operators_compare_versions_not_references()
    {
        var a = NuGetVersion.TryParse("1.2.0");
        var b = NuGetVersion.TryParse("1.2.0.0");
        Assert.True(a == b);
        Assert.False(a != b);
        Assert.True(a != NuGetVersion.TryParse("1.2.1"));
        Assert.True(a != null);
        Assert.True((NuGetVersion?)null == null);
    }
}

public sealed class NuGetCliTests
{
    [Fact]
    public void Parses_the_configured_sources()
    {
        const string output = """
            Registered Sources:
              1.  nuget.org [Enabled]
                  https://api.nuget.org/v3/index.json
              2.  My Company Feed [Disabled]
                  https://pkgs.example.com/nuget/v3/index.json
              3.  local [Enabled]
                  /home/me/packages
            """;

        var sources = NuGetCli.ParseSources(output);

        Assert.Equal(3, sources.Count);
        Assert.Equal(new NuGetSource("nuget.org", "https://api.nuget.org/v3/index.json", true), sources[0]);
        Assert.Equal("My Company Feed", sources[1].Name);
        Assert.False(sources[1].IsEnabled);
        Assert.True(sources[2].IsLocalFolder);
    }

    [Fact]
    public void Parses_installed_packages_across_frameworks_and_skips_implicit_ones()
    {
        const string output = """
            {
              "version": 1,
              "projects": [ { "path": "/p/App.csproj", "frameworks": [
                { "framework": "net8.0", "topLevelPackages": [
                  { "id": "Avalonia", "requestedVersion": "11.0.0", "resolvedVersion": "11.0.0" },
                  { "id": "Microsoft.NETCore.App.Ref", "requestedVersion": "8.0.0", "resolvedVersion": "8.0.0", "autoReferenced": true } ] },
                { "framework": "net10.0", "topLevelPackages": [
                  { "id": "Avalonia", "requestedVersion": "11.0.0", "resolvedVersion": "11.0.0" } ] } ] } ]
            }
            """;

        var installed = NuGetCli.ParseInstalled(output);

        Assert.Null(installed.Problem);
        var avalonia = Assert.Single(installed.Packages);
        Assert.Equal("Avalonia", avalonia.Id);
        Assert.Equal("11.0.0", avalonia.ResolvedVersion);
        Assert.Equal(["net8.0", "net10.0"], avalonia.Frameworks);
    }

    [Fact]
    public void Reads_restore_errors_without_the_project_paths_and_only_once()
    {
        const string output = """
              Determining projects to restore...
            /src/App/App.csproj : error NU1605: Warning As Error: Detected package downgrade: TextMateSharp from 3.0.2 to 3.0.1. Reference the package directly from the project to select a different version.  [/src/App.sln]
            /src/App/App.csproj : error NU1605:  App -> Editor -> TextMateSharp (>= 3.0.2) [/src/App.sln]
              Failed to restore /src/App/App.csproj (in 120 ms).
            /src/App/App.csproj : error NU1605: Warning As Error: Detected package downgrade: TextMateSharp from 3.0.2 to 3.0.1. Reference the package directly from the project to select a different version.  [/src/App.sln]
            """;
        Assert.Equal(
        [
            "NU1605: Detected package downgrade: TextMateSharp from 3.0.2 to 3.0.1. Reference the package directly from the project to select a different version.",
            "NU1605:  App -> Editor -> TextMateSharp (>= 3.0.2)"
        ], NuGetCli.RestoreErrors(output));
    }

    [Fact]
    public void Reports_a_project_that_isnt_restored()
    {
        const string output = """
            { "version": 1, "problems": [ { "level": "error", "text": "No assets file was found for '/p/App.csproj'. Please run restore before running this command." } ] }
            """;

        var installed = NuGetCli.ParseInstalled(output);

        Assert.Empty(installed.Packages);
        Assert.Contains("run restore", installed.Problem);
    }

    // A -> B -> C, D -> C, and A -> D (D is top-level too); the SDK's ILLink -> E only. net10.0 adds D -> F.
    private const string Assets = """
        {
          "targets": {
            "net8.0": {
              "A/1.0.0": { "type": "package", "dependencies": { "B": "1.0.0", "D": "1.0.0" } },
              "B/1.0.0": { "type": "package", "dependencies": { "C": "2.0.0" } },
              "C/2.0.0": { "type": "package" },
              "D/1.0.0": { "type": "package", "dependencies": { "C": "2.0.0" } },
              "ILLink/9.0.0": { "type": "package", "dependencies": { "E": "1.0.0" } },
              "E/1.0.0": { "type": "package" }
            },
            "net10.0": {
              "A/1.0.0": { "type": "package", "dependencies": { "B": "1.0.0", "D": "1.0.0" } },
              "B/1.0.0": { "type": "package", "dependencies": { "C": "2.0.0" } },
              "C/2.0.0": { "type": "package" },
              "D/1.0.0": { "type": "package", "dependencies": { "C": "2.0.0", "F": "3.0.0" } },
              "F/3.0.0": { "type": "package" }
            }
          },
          "libraries": {},
          "project": { "frameworks": {
            "net8.0": { "dependencies": {
              "A": { "version": "[1.0.0, )" },
              "D": { "version": "[1.0.0, )" },
              "ILLink": { "version": "[9.0.0, )", "autoReferenced": true } } },
            "net10.0": { "dependencies": {
              "A": { "version": "[1.0.0, )" },
              "D": { "version": "[1.0.0, )" } } } } }
        }
        """;

    [Fact]
    public void Finds_transitive_packages_and_the_top_level_packages_that_bring_them_in()
    {
        using var json = JsonDocument.Parse(Assets);

        var transitive = NuGetService.Transitive(ProjectAssets.Parse(json.RootElement));

        Assert.Equal(["B", "C", "F"], transitive.Select(p => p.Id));   // not D (top-level), not E (only the SDK's)
        Assert.Equal(["A"], transitive.Single(p => p.Id == "B").ReferencedBy);
        Assert.Equal(["A", "D"], transitive.Single(p => p.Id == "C").ReferencedBy);   // through B, and directly from D
        Assert.Equal("2.0.0", transitive.Single(p => p.Id == "C").Version);
        Assert.Equal(["A", "D"], transitive.Single(p => p.Id == "F").ReferencedBy);   // net10.0 only: A -> D -> F
    }
}

public sealed class NuGetLocalPackagesTests
{
    [Fact]
    public void Reads_a_downloaded_package_from_its_nuspec()
    {
        using var workspace = new TempWorkspace();
        workspace.Write("demo.package/1.2.0/demo.package.nuspec", """
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>Demo.Package</id>
                <version>1.2.0</version>
                <authors>Someone</authors>
                <license type="expression">MIT</license>
                <icon>images\icon.png</icon>
                <projectUrl>https://example.com/demo</projectUrl>
                <description>A demo.</description>
                <tags>ui demo</tags>
                <dependencies>
                  <group targetFramework="net8.0">
                    <dependency id="Other" version="2.0.0" />
                  </group>
                </dependencies>
              </metadata>
            </package>
            """);
        var icon = workspace.Write("demo.package/1.2.0/images/icon.png", "png");

        var details = new NuGetLocalPackages(workspace.Root).TryGetDetails("Demo.Package", "1.2.0");

        Assert.NotNull(details);
        Assert.Equal("Demo.Package", details.Id);
        Assert.Equal("MIT", details.LicenseExpression);
        Assert.Equal(["ui", "demo"], details.Tags);
        Assert.Equal(icon, details.LocalIconPath);
        var group = Assert.Single(details.DependencyGroups);
        Assert.Equal("net8.0", group.TargetFramework);
        Assert.Equal("Other", group.Dependencies.Single().Id);
    }

    [Fact]
    public void Returns_null_for_a_package_that_isnt_downloaded()
    {
        using var workspace = new TempWorkspace();
        Assert.Null(new NuGetLocalPackages(workspace.Root).TryGetDetails("Nope", "1.0.0"));
    }
}

public sealed class NuGetVulnerabilityTests
{
    [Theory]
    [InlineData("(, 4.3.1)", "4.3.0", true)]
    [InlineData("(, 4.3.1)", "4.3.1", false)]
    [InlineData("[2.1.0, 2.1.13)", "2.1.0", true)]
    [InlineData("[2.1.0, 2.1.13)", "2.0.9", false)]
    [InlineData("(1.0, 2.0]", "1.0", false)]
    [InlineData("(1.0, 2.0]", "2.0", true)]
    [InlineData("(1.0,)", "99.0", true)]
    [InlineData("[1.5]", "1.5.0", true)]
    [InlineData("[1.5]", "1.5.1", false)]
    [InlineData("1.5", "1.4", false)]                     // a bare version is a floor
    [InlineData("1.5", "3.0", true)]
    [InlineData("(, 8.0.5)", "8.0.5-preview.1", true)]    // a prerelease is below its release
    public void Version_ranges_contain_the_right_versions(string range, string version, bool contains)
        => Assert.Equal(contains, NuGetVersionRange.TryParse(range)!.Contains(NuGetVersion.TryParse(version)!));

    [Theory]
    [InlineData("")]
    [InlineData("[1.0")]
    [InlineData("(1.0)")]
    [InlineData("[1.0, 2.0, 3.0]")]
    [InlineData("[x, 2.0)")]
    public void Rejects_what_isnt_a_range(string text) => Assert.Null(NuGetVersionRange.TryParse(text));

    [Fact]
    public void Finds_a_versions_advisories_worst_first_from_merged_pages()
    {
        using var basePage = JsonDocument.Parse("""
            {
              "system.text.json": [
                { "url": "https://example.org/moderate", "severity": 1, "versions": "(, 8.0.4)" },
                { "url": "https://example.org/high", "severity": 2, "versions": "[8.0.0, 8.0.5)" }
              ],
              "broken": [ { "url": "https://example.org/x", "severity": 3, "versions": "not a range" } ]
            }
            """);
        using var updatePage = JsonDocument.Parse("""
            { "newtonsoft.json": [ { "url": "https://example.org/critical", "severity": 3, "versions": "(, 13.0.1)" } ] }
            """);
        var index = NuGetVulnerabilityIndex.Merge([NuGetVulnerabilityIndex.Parse(basePage.RootElement), NuGetVulnerabilityIndex.Parse(updatePage.RootElement)]);

        Assert.Equal(["High", "Moderate"], index.Find("System.Text.Json", "8.0.3").Select(v => v.SeverityName));
        Assert.Equal(["High"], index.Find("System.Text.Json", "8.0.4").Select(v => v.SeverityName));
        Assert.Empty(index.Find("System.Text.Json", "8.0.5"));
        Assert.True(index.Find("Newtonsoft.Json", "12.0.3") is [{ IsSevere: true, AdvisoryUrl: "https://example.org/critical" }]);
        Assert.Empty(index.Find("Broken", "1.0"));
        Assert.Empty(index.Find("Unknown.Package", "1.0"));
    }
}
