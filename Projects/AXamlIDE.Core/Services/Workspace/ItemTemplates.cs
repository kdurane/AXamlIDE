using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Services.Processes;

namespace AXamlIDE.Services.Workspace;

/// <summary>
/// One file an item template writes: <see cref="Text"/>, or, with <see cref="DotnetNew"/>, whatever
/// `dotnet new &lt;DotnetNew&gt;` writes in the file's folder (content that follows the installed SDK).
/// </summary>
public sealed record NewItemFile(string Path, string Text, IReadOnlyList<string>? DotnetNew = null);

/// <summary>
/// An entry in Add New Item: what it's called, where it's listed, and the files it writes
/// for a name and namespace. <see cref="Extension"/> is the main file's ("MainView" + ".axaml").
/// <see cref="FixedName"/> templates always write DefaultName + Extension (".editorconfig", "global.json"), and
/// <see cref="DotnetNew"/> ones get their content from `dotnet new` when they're written.
/// </summary>
public sealed record ItemTemplate(
    string Name, string Category, string Description, string DefaultName, string Extension, bool NeedsIdentifier,
    Func<string, string, IReadOnlyList<(string Extension, string Text)>> Files,
    bool FixedName = false, IReadOnlyList<string>? DotnetNew = null);

/// <summary>
/// The Add New Item templates (C#, Avalonia, Test, Configuration, General) and how a new item is planned: its namespace from the project
/// and folder (RootNamespace + the folders below the project), its files, and the checks
/// (a valid name, nothing there already). The Avalonia ones are what `dotnet new avalonia.usercontrol` and friends
/// write. Projects/AXamlIDE.Tests covers them.
/// </summary>
public static partial class ItemTemplates
{
    public const string CSharp = "C#";
    public const string Avalonia = "Avalonia";
    public const string Test = "Test";
    public const string Configuration = "Configuration";
    public const string General = "General";

    public static IReadOnlyList<ItemTemplate> All { get; } =
    [
        Code("Class", "An empty class.", "Class1", (ns, name) => $$"""
            namespace {{ns}};

            public class {{name}}
            {
            }
            """),
        Code("Interface", "An empty interface.", "IInterface1", (ns, name) => $$"""
            namespace {{ns}};

            public interface {{name}}
            {
            }
            """),
        Code("Record", "An immutable record class.", "Record1", (ns, name) => $$"""
            namespace {{ns}};

            public sealed record {{name}}();
            """),
        Code("Enum", "An enumeration.", "Enum1", (ns, name) => $$"""
            namespace {{ns}};

            public enum {{name}}
            {
            }
            """),
        Code("Struct", "A value type.", "Struct1", (ns, name) => $$"""
            namespace {{ns}};

            public struct {{name}}
            {
            }
            """),
        Code("Code File", "An empty C# file with just the namespace.", "CodeFile1", (ns, _) => $$"""
            namespace {{ns}};
            """),

        new("User Control", Avalonia, "A control made of other controls: MyView.axaml with its code-behind.", "UserControl1", ".axaml", true,
            (ns, name) =>
            [
                (".axaml", $$"""
                    <UserControl xmlns="https://github.com/avaloniaui"
                                 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                 xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                                 xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                                 mc:Ignorable="d" d:DesignWidth="800" d:DesignHeight="450"
                                 x:Class="{{ns}}.{{name}}">
                        Welcome to Avalonia!
                    </UserControl>
                    """),
                (".axaml.cs", CodeBehind(ns, name, "UserControl"))
            ]),
        new("Window", Avalonia, "A top-level window with its code-behind.", "Window1", ".axaml", true,
            (ns, name) =>
            [
                (".axaml", $$"""
                    <Window xmlns="https://github.com/avaloniaui"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                            xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                            xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                            mc:Ignorable="d" d:DesignWidth="800" d:DesignHeight="450"
                            x:Class="{{ns}}.{{name}}"
                            Title="{{name}}">
                        Welcome to Avalonia!
                    </Window>
                    """),
                (".axaml.cs", CodeBehind(ns, name, "Window"))
            ]),
        Page("Content Page", "ContentPage", "A page with one piece of content (Avalonia 12 and later), with its code-behind.", """
                        Welcome to Avalonia!
                    """),
        Page("Navigation Page", "NavigationPage", "A page that pushes and pops other pages, with a back button (Avalonia 12 and later).", """
                        <ContentPage Header="Welcome">
                            <TextBlock Text="Welcome to Avalonia!"
                                       HorizontalAlignment="Center"
                                       VerticalAlignment="Center" />
                        </ContentPage>
                    """),
        Page("Tabbed Page", "TabbedPage", "A page of tabs, each a page of its own (Avalonia 12 and later).", """
                        <ContentPage Header="Page 1">
                            <TextBlock Text="Page 1"
                                       HorizontalAlignment="Center"
                                       VerticalAlignment="Center" />
                        </ContentPage>
                        <ContentPage Header="Page 2">
                            <TextBlock Text="Page 2"
                                       HorizontalAlignment="Center"
                                       VerticalAlignment="Center" />
                        </ContentPage>
                    """),
        Page("Drawer Page", "DrawerPage", "A page with a side drawer for navigation (Avalonia 12 and later).", """
                        <DrawerPage.DrawerHeader>
                            <Label Margin="10" HorizontalAlignment="Center">Welcome</Label>
                        </DrawerPage.DrawerHeader>
                        <DrawerPage.Drawer>
                        </DrawerPage.Drawer>
                        <ContentPage>
                            Welcome to Avalonia!
                        </ContentPage>
                    """),
        new("Templated Control", Avalonia, "A lookless control: the class and a ControlTheme with its template (add the .axaml to App.axaml's resources).", "TemplatedControl1", ".cs", true,
            (ns, name) =>
            [
                (".cs", $$"""
                    using Avalonia.Controls.Primitives;

                    namespace {{ns}};

                    public class {{name}} : TemplatedControl
                    {
                    }
                    """),
                (".axaml", $$"""
                    <ResourceDictionary xmlns="https://github.com/avaloniaui"
                                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                        xmlns:controls="using:{{ns}}">
                        <Design.PreviewWith>
                            <controls:{{name}} />
                        </Design.PreviewWith>

                        <ControlTheme x:Key="{x:Type controls:{{name}}}" TargetType="controls:{{name}}">
                            <Setter Property="Template">
                                <ControlTemplate>
                                    <TextBlock Text="Templated Control" />
                                </ControlTemplate>
                            </Setter>
                        </ControlTheme>
                    </ResourceDictionary>
                    """)
            ]),
        new("Styles", Avalonia, "A Styles file (include it with <StyleInclude Source=\"...\" />).", "Styles1", ".axaml", false,
            (_, _) =>
            [
                (".axaml", """
                    <Styles xmlns="https://github.com/avaloniaui"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                        <Design.PreviewWith>
                            <Border Padding="20">
                                <!-- Add controls for the previewer here -->
                            </Border>
                        </Design.PreviewWith>

                        <!-- Add styles here -->
                    </Styles>
                    """)
            ]),
        new("Resource Dictionary", Avalonia, "Brushes, themes and other resources (include it with <ResourceInclude Source=\"...\" />).", "Resources1", ".axaml", false,
            (_, _) =>
            [
                (".axaml", """
                    <ResourceDictionary xmlns="https://github.com/avaloniaui"
                                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                        <!-- Add resources here -->
                    </ResourceDictionary>
                    """)
            ]),
        new("View Model", Avalonia, "A view model for CommunityToolkit.Mvvm: [ObservableProperty] and [RelayCommand] generate the rest.", "MainViewModel", ".cs", true,
            (ns, name) =>
            [
                (".cs", $$"""
                    using CommunityToolkit.Mvvm.ComponentModel;
                    using CommunityToolkit.Mvvm.Input;

                    namespace {{ns}};

                    public partial class {{name}} : ObservableObject
                    {
                        [ObservableProperty]
                        public partial string Title { get; set; } = "";
                    }
                    """)
            ]),

        TestClass("xUnit Test Class", "A test class for xUnit: [Fact] tests, [Theory] with [InlineData] for cases.", "Xunit", "", "Fact"),
        TestClass("NUnit Test Class", "A test class for NUnit: [Test] tests, [TestCase] for cases.", "NUnit.Framework", "[TestFixture]\n", "Test"),
        TestClass("MSTest Test Class", "A test class for MSTest: [TestMethod] tests, [DataRow] for cases.", "Microsoft.VisualStudio.TestTools.UnitTesting", "[TestClass]\n", "TestMethod"),

        Config("EditorConfig (.NET)", "An .editorconfig with the .NET SDK's code style and naming rules filled in, ready to adjust. Usually goes in the solution's folder.",
            "", ".editorconfig", ["editorconfig"]),
        Config("EditorConfig (empty)", "An .editorconfig with just 'root = true': add the rules you want. Usually goes in the solution's folder.",
            "", ".editorconfig", text: """
                root = true

                [*]
                """),
        Config("gitignore (.NET)", "The .NET SDK's .gitignore: build output (bin, obj), IDE folders, user files and NuGet packages.",
            "", ".gitignore", ["gitignore"]),
        Config("gitattributes", "Line endings for Git: normalised in the repository, the platform's own in working copies.", "", ".gitattributes", text: """
            # Line endings: LF in the repository, the platform's own in working copies.
            * text=auto

            # Scripts that need one ending wherever they're checked out.
            *.sh text eol=lf
            *.cmd text eol=crlf
            *.bat text eol=crlf
            """),
        Config("global.json", "Pins the .NET SDK the folder builds with to the one installed now (and rolls forward to newer patches).",
            "global", ".json", ["globaljson", "--roll-forward", "latestPatch"]),
        Config("NuGet Config", "Package sources for the folder and below: nuget.org only, ignoring the machine's other sources.", "nuget", ".config", text: """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <!-- Remove <clear /> to keep the machine's other package sources as well. -->
                <clear />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
            </configuration>
            """),
        Config("Directory.Build.props", "MSBuild properties shared by every project in the folder and below (TargetFramework, Nullable, LangVersion...).",
            "Directory.Build", ".props", text: """
                <Project>
                  <!-- Applies to every project in this folder and below, before the project file. -->
                  <PropertyGroup>
                  </PropertyGroup>
                </Project>
                """),
        Config("Directory.Build.targets", "MSBuild targets and items shared by every project in the folder and below, applied after the project file.",
            "Directory.Build", ".targets", text: """
                <Project>
                  <!-- Applies to every project in this folder and below, after the project file. -->
                </Project>
                """),
        Config("Directory.Packages.props", "Central package management: package versions in one file, PackageReference without Version in the projects. Projects that still give a Version won't build until it's moved here.",
            "Directory.Packages", ".props", text: """
                <Project>
                  <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                  </PropertyGroup>
                  <ItemGroup>
                    <!-- <PackageVersion Include="Package.Name" Version="1.0.0" /> -->
                  </ItemGroup>
                </Project>
                """),

        Plain("Resources File", "Strings and other resources (.resx), read with ResourceManager; the usual way to translate an app.", "Resources1", ".resx", """
            <?xml version="1.0" encoding="utf-8"?>
            <root>
              <resheader name="resmimetype">
                <value>text/microsoft-resx</value>
              </resheader>
              <resheader name="version">
                <value>2.0</value>
              </resheader>
              <resheader name="reader">
                <value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value>
              </resheader>
              <resheader name="writer">
                <value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value>
              </resheader>
            </root>
            """),
        Plain("Text File", "An empty text file.", "TextFile1", ".txt", ""),
        Plain("JSON File", "A JSON file.", "JsonFile1", ".json", "{\n}\n"),
        Plain("XML File", "An XML file.", "XmlFile1", ".xml", "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"),
        Plain("Markdown File", "A Markdown file (README, notes).", "README", ".md", ""),
    ];

    public static IReadOnlyList<string> Categories { get; } = [CSharp, Avalonia, Test, Configuration, General];

    /// <summary>
    /// The files to write for <paramref name="name"/> (with or without the extension), or why not: an invalid name
    /// (a C# identifier where there's a class), or a file that's already there. A <see cref="ItemTemplate.FixedName"/>
    /// template ignores the name.
    /// </summary>
    public static (IReadOnlyList<NewItemFile> Files, string? Error) Plan(ItemTemplate template, string folder, string name)
    {
        name = template.FixedName ? template.DefaultName : name.Trim();
        if (name.EndsWith(template.Extension, StringComparison.OrdinalIgnoreCase))
            name = name[..^template.Extension.Length];
        if (name.Length == 0 && !template.FixedName)
            return ([], "Enter a name.");
        if (FileOperations.InvalidNameReason(name + template.Extension) is { } reason)
            return ([], reason);
        if (template.NeedsIdentifier && !Identifier().IsMatch(name))
            return ([], $"'{name}' isn't a valid C# name: use letters, digits and _, not starting with a digit.");

        var files = template.Files(NamespaceFor(folder), name)
            .Select(file => new NewItemFile(Path.Combine(folder, name + file.Extension), Normalize(file.Text), template.DotnetNew))
            .ToList();
        if (files.FirstOrDefault(file => File.Exists(file.Path) || Directory.Exists(file.Path)) is { } existing)
            return ([], $"'{Path.GetFileName(existing.Path)}' already exists here.");
        return (files, null);
    }

    /// <summary>
    /// Writes the planned files (never over an existing one). The first is the one to open. A
    /// <see cref="NewItemFile.DotnetNew"/> file is made by `dotnet new` in its folder; IOException if that fails.
    /// </summary>
    public static async Task WriteAsync(IReadOnlyList<NewItemFile> files, CancellationToken ct = default)
    {
        foreach (var file in files)
        {
            if (file.DotnetNew is { } arguments)
            {
                await DotnetNewAsync(file.Path, arguments, ct);
                continue;
            }
            await using var stream = new FileStream(file.Path, FileMode.CreateNew, FileAccess.Write);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(file.Text);
        }
    }

    private static async Task DotnetNewAsync(string path, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        if (File.Exists(path))
            throw new IOException($"'{Path.GetFileName(path)}' already exists here.");
        var folder = Path.GetDirectoryName(path)!;
        var output = new List<string>();
        int exitCode;
        try
        {
            exitCode = await LineProcess.RunAsync("dotnet", folder, ["new", .. arguments], output.Add, ct,
                new Dictionary<string, string> { ["DOTNET_NOLOGO"] = "1", ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1" });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new IOException("the .NET SDK (dotnet) wasn't found.");
        }
        if (exitCode != 0 || !File.Exists(path))
        {
            var reason = output.FirstOrDefault(line => line.Trim().Length > 0)?.Trim();
            throw new IOException($"'dotnet new {arguments[0]}' failed{(reason is null ? "." : $": {reason}")}");
        }
    }

    /// <summary>
    /// The namespace for code in <paramref name="folder"/>: the nearest project's RootNamespace (else its file name)
    /// plus the folders below it; just the folder's name outside a project.
    /// </summary>
    public static string NamespaceFor(string folder)
        => ProjectNamespaceFor(folder)
           ?? SafeIdentifier(Path.GetFileName(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar)));

    /// <summary>
    /// Like <see cref="NamespaceFor"/>, but null when the folder isn't in a project. The folder doesn't have to exist
    /// yet (where a folder is about to be moved to).
    /// </summary>
    public static string? ProjectNamespaceFor(string folder)
    {
        folder = Path.GetFullPath(folder);
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
        {
            if (!dir.Exists)
                continue;
            var project = dir.EnumerateFiles("*.csproj").FirstOrDefault();
            if (project is null)
                continue;
            var root = RootNamespace().Match(File.ReadAllText(project.FullName)) is { Success: true } match
                ? match.Groups[1].Value.Trim()
                : Path.GetFileNameWithoutExtension(project.Name);
            var below = Path.GetRelativePath(dir.FullName, folder);
            var parts = below == "." ? [] : below.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Join(".", new[] { root }.Concat(parts).Select(SafeIdentifier));
        }
        return null;
    }

    private static string SafeIdentifier(string part)
    {
        var safe = string.Join(".", part.Split('.').Select(piece =>
        {
            var cleaned = string.Concat(piece.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_'));
            return cleaned.Length == 0 || char.IsDigit(cleaned[0]) ? "_" + cleaned : cleaned;
        }));
        return safe;
    }

    /// <summary>Raw strings use \n; files get the system's line ending and end with one.</summary>
    private static string Normalize(string text)
    {
        var lines = text.Replace("\r\n", "\n");
        if (lines.Length > 0 && !lines.EndsWith('\n'))
            lines += "\n";
        return lines.Replace("\n", Environment.NewLine);
    }

    private static ItemTemplate Code(string name, string description, string defaultName, Func<string, string, string> text)
        => new(name, CSharp, description, defaultName, ".cs", true, (ns, n) => [(".cs", text(ns, n))]);

    private static ItemTemplate Plain(string name, string description, string defaultName, string extension, string text)
        => new(name, General, description, defaultName, extension, false, (_, _) => [(extension, text)]);

    /// <summary>A file with a set name (.editorconfig, global.json): its text, or what `dotnet new` writes.</summary>
    private static ItemTemplate Config(string name, string description, string fileName, string extension,
        IReadOnlyList<string>? dotnetNew = null, string text = "")
        => new(name, Configuration, description, fileName, extension, false, (_, _) => [(extension, text)], FixedName: true, DotnetNew: dotnetNew);

    /// <summary>An Avalonia 12 page (ContentPage, TabbedPage...) and its code-behind, as `dotnet new avalonia.*page` writes them.</summary>
    private static ItemTemplate Page(string name, string baseType, string description, string content)
    {
        var indent = new string(' ', baseType.Length + 1);
        return new(name, Avalonia, description, baseType + "1", ".axaml", true, (ns, n) =>
        [
            (".axaml", $$"""
                <{{baseType}} xmlns="https://github.com/avaloniaui"
                {{indent}}xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                {{indent}}xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                {{indent}}xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                {{indent}}mc:Ignorable="d" d:DesignWidth="800" d:DesignHeight="450"
                {{indent}}x:Class="{{ns}}.{{n}}">
                {{content}}
                </{{baseType}}>
                """),
            (".axaml.cs", CodeBehind(ns, n, baseType))
        ]);
    }

    /// <summary>A test class for one framework: its namespace, class attribute (if it needs one) and test attribute.</summary>
    private static ItemTemplate TestClass(string name, string description, string usingNamespace, string classAttribute, string testAttribute)
        => new(name, Test, description, "Class1Tests", ".cs", true, (ns, n) =>
        [
            (".cs", $$"""
                using {{usingNamespace}};

                namespace {{ns}};

                {{classAttribute}}public class {{n}}
                {
                    [{{testAttribute}}]
                    public void Test1()
                    {
                    }
                }
                """)
        ]);

    private static string CodeBehind(string ns, string name, string baseType) => $$"""
        using Avalonia.Controls;

        namespace {{ns}};

        public partial class {{name}} : {{baseType}}
        {
            public {{name}}()
            {
                InitializeComponent();
            }
        }
        """;

    [GeneratedRegex(@"^[\p{L}_][\p{L}\p{Nd}_]*$")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"<RootNamespace>\s*([^<]+?)\s*</RootNamespace>")]
    private static partial Regex RootNamespace();
}
