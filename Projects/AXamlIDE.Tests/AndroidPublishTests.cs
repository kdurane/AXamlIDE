using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Models;
using AXamlIDE.Services.Publishing;
using AXamlIDE.Services.Running;

namespace AXamlIDE.Tests;

public sealed class AndroidPublishTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    private const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
            <PropertyGroup>
                <TargetFramework>net10.0-android</TargetFramework>
                <!-- <ApplicationVersion>99</ApplicationVersion> -->
                <ApplicationVersion>7</ApplicationVersion>
                <ApplicationDisplayVersion>1.2</ApplicationDisplayVersion>
            </PropertyGroup>
        </Project>
        """;

    private PublishProfile Profile(AndroidPackageKind kind)
    {
        var project = _workspace.Write("App/App.csproj", Project);
        return PublishProfileStore.NewProfile(project, PublishTargets.Android, "out/", "net10.0-android") with
        {
            Android = new AndroidPackaging(kind, "/keys/app.keystore", "app")
        };
    }

    [Theory]
    [InlineData(AndroidPackageKind.Apk, "apk", "apk")]
    [InlineData(AndroidPackageKind.Bundle, "aab", "aab")]
    [InlineData(AndroidPackageKind.Both, "aab", "aab;apk")]
    public void A_profile_round_trips_without_saying_it_is_not_self_contained(AndroidPackageKind kind, string main, string all)
    {
        var profile = Profile(kind);
        PublishProfileStore.Save(profile);

        Assert.Equal(profile, PublishProfileStore.Read(profile.FilePath));
        var text = File.ReadAllText(profile.FilePath);
        Assert.Contains($"<AndroidPackageFormat>{main}</AndroidPackageFormat>", text);
        Assert.Contains($"<AndroidPackageFormats>{all}</AndroidPackageFormats>", text);
        Assert.DoesNotContain("SelfContained", text);
        Assert.DoesNotContain("Pass", text);
    }

    [Fact]
    public void Passwords_are_only_in_the_environment()
    {
        var sdk = new AndroidSdk("/sdk", "/jdk");
        var arguments = AndroidPublish.Arguments(_workspace.PathOf("App/App.csproj"), Profile(AndroidPackageKind.Apk), sdk);
        var environment = AndroidPublish.Environment(sdk, new AndroidKeyPasswords("store-secret", "key-secret"));

        Assert.DoesNotContain(arguments, argument => argument.Contains("secret"));
        foreach (var (property, secret) in new[] { ("AndroidSigningStorePass", "store-secret"), ("AndroidSigningKeyPass", "key-secret") })
        {
            var prefix = $"-p:{property}=env:";
            Assert.Equal(secret, environment[arguments.Single(argument => argument.StartsWith(prefix))[prefix.Length..]]);
        }
        Assert.Equal("/jdk", environment["JAVA_HOME"]);
    }

    [Fact]
    public void Android_is_only_offered_to_android_projects()
    {
        Assert.Equal([PublishTargets.Folder], PublishTargets.For(["net10.0"]));
        Assert.Equal(PublishTargets.Android, PublishTargets.For(["net10.0", "net10.0-android"])[0]);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Changing_the_version_leaves_the_rest_alone(string newline)
    {
        var project = Project.ReplaceLineEndings(newline);
        var expected = project.Replace("<ApplicationVersion>7<", "<ApplicationVersion>8<").Replace(">1.2<", ">1.3 &amp; up<");
        Assert.Equal(expected, AndroidVersionFile.Change(project, new AndroidAppVersion("1.3 & up", 8)));
        Assert.Equal(project, AndroidVersionFile.Change(project, new AndroidAppVersion("1.2", 7)));
    }

    [Fact]
    public void A_version_that_is_not_there_is_added()
    {
        const string project = "<Project>\n  <PropertyGroup>\n    <A>1</A>\n  </PropertyGroup>\n</Project>";
        Assert.Equal("<Project>\n  <PropertyGroup>\n    <A>1</A>\n    <ApplicationDisplayVersion>1.1</ApplicationDisplayVersion>\n"
                     + "    <ApplicationVersion>2</ApplicationVersion>\n  </PropertyGroup>\n</Project>",
            AndroidVersionFile.Change(project, new AndroidAppVersion("1.1", 2)));
    }

    [Fact]
    public void A_version_from_elsewhere_is_shown_but_not_editable()
    {
        Assert.Null(AndroidVersionFile.Describe(Project, "1.2", "7", "<manifest />").ReadOnlyReason);

        var overridden = AndroidVersionFile.Describe(Project, "1.2", "42", null);
        Assert.Equal("42", overridden.Code);
        Assert.NotNull(overridden.ReadOnlyReason);

        var calculated = Project.Replace(">7<", ">$(BuildNumber)<");
        Assert.NotNull(AndroidVersionFile.Describe(calculated, "1.2", "7", null).ReadOnlyReason);
        Assert.Null(AndroidVersionFile.Change(calculated, new AndroidAppVersion("1.2", 8)));

        var manifest = "<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\" android:versionCode=\"12\" />";
        var inManifest = AndroidVersionFile.Describe(Project, "1.2", "7", manifest);
        Assert.Equal("12", inManifest.Code);
        Assert.NotNull(inManifest.ReadOnlyReason);
    }

    [Fact]
    public void Names_are_escaped_for_the_certificate()
        => Assert.Equal("Smith\\, Jones \\+ Co", AndroidKeyTool.EscapeName(" Smith, Jones + Co "));

    [Fact]
    public async Task Makes_a_key_and_checks_its_passwords()
    {
        if (AndroidSdk.Find()?.JavaDirectory is null)
            return;   // needs a JDK's keytool
        var tool = AndroidKeyTool.Find();
        var path = _workspace.PathOf("keys/app.keystore");
        var right = new AndroidKeyPasswords("pa ss;\"1", "pa ss;\"1");

        Assert.Null(await tool.CreateAsync(path, "MyApp", right.Store, "Smith, Jones + Co"));
        Assert.NotNull(await tool.CreateAsync(path, "MyApp", right.Store, "x"));   // never over an existing key

        var checks = await Task.WhenAll(
            tool.CheckAsync(path, "MyApp", right),
            tool.CheckAsync(path, "MyApp", right with { Key = "ignored" }),
            tool.CheckAsync(path, "MyApp", right with { Store = "wrong-one" }),
            tool.CheckAsync(path, "other", right));
        Assert.Null(checks[0].Error);
        Assert.Equal(95, checks[0].Fingerprint!.Length);   // 32 bytes as AA:BB...
        Assert.Equal(right, checks[1].Passwords);   // a PKCS12 keystore has only the one password
        Assert.Equal("The keystore password is wrong.", checks[2].Error);
        Assert.Contains("myapp", checks[3].Error);
    }
}
