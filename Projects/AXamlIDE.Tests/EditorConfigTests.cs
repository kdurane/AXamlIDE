using System;
using System.Collections.Generic;
using System.IO;
using AXamlIDE.Services.Indentation;
using Xunit;

namespace AXamlIDE.Tests;

public sealed class EditorConfigGlobTests
{
    [Theory]
    [InlineData("*", "a.cs", true)]
    [InlineData("*", "src/deep/a.cs", true)]                // no '/': the name, in any folder
    [InlineData("*.cs", "src/a.cs", true)]
    [InlineData("*.cs", "src/a.csx", false)]
    [InlineData("*.{cs,axaml}", "Views/Main.axaml", true)]
    [InlineData("*.{cs,axaml}", "Main.json", false)]
    [InlineData("{*.json,*.yml}", "a.yml", true)]
    [InlineData("*.{json,{yml,yaml}}", "a.yaml", true)]     // nested braces
    [InlineData("src/*.cs", "src/a.cs", true)]
    [InlineData("src/*.cs", "src/sub/a.cs", false)]         // * stops at '/'
    [InlineData("src/**.cs", "src/sub/a.cs", true)]
    [InlineData("src/**/a.cs", "src/a.cs", true)]           // ** can be no folders at all
    [InlineData("/a.cs", "a.cs", true)]
    [InlineData("/a.cs", "sub/a.cs", false)]                // leading '/': only at the top
    [InlineData("?.cs", "a.cs", true)]
    [InlineData("?.cs", "ab.cs", false)]
    [InlineData("[abc].cs", "b.cs", true)]
    [InlineData("[!abc].cs", "b.cs", false)]
    [InlineData("[a-c].cs", "c.cs", true)]
    [InlineData("file{1..3}.txt", "file2.txt", true)]
    [InlineData("file{1..3}.txt", "file12.txt", false)]
    [InlineData("{x}.cs", "{x}.cs", true)]                  // one item: literal braces
    [InlineData("\\*.cs", "*.cs", true)]
    [InlineData("\\*.cs", "a.cs", false)]
    [InlineData("Makefile", "sub/Makefile", true)]
    public void Matches(string glob, string path, bool expected)
        => Assert.Equal(expected, EditorConfigFile.GlobMatches(glob, path));
}

public sealed class EditorConfigFileTests
{
    [Fact]
    public void Parses_root_sections_and_comments()
    {
        var file = EditorConfigFile.Parse("""
            # top comment
            root = TRUE

            [*]
            Indent_Style = Space
            ; another comment
            indent_size = 2
            custom_key = KeepsCase

            [*.cs]
            indent_size = 4
            """);
        Assert.True(file.IsRoot);
        Assert.Equal(2, file.Sections.Count);
        Assert.Equal("*", file.Sections[0].Glob);
        Assert.Contains(new KeyValuePair<string, string>("indent_style", "space"), file.Sections[0].Properties);
        Assert.Contains(new KeyValuePair<string, string>("custom_key", "KeepsCase"), file.Sections[0].Properties);
        Assert.Equal("*.cs", file.Sections[1].Glob);
    }

    [Fact]
    public void Root_inside_a_section_isnt_the_root()
        => Assert.False(EditorConfigFile.Parse("[*]\nroot = true").IsRoot);
}

public sealed class EditorConfigReaderTests : IDisposable
{
    private readonly string _top = Path.Combine(Path.GetTempPath(), "axamlide-editorconfig-" + Guid.NewGuid().ToString("N"));

    public EditorConfigReaderTests() => Directory.CreateDirectory(Path.Combine(_top, "repo", "src"));

    public void Dispose() => Directory.Delete(_top, recursive: true);

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_top, relative);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Nearer_files_and_later_sections_win()
    {
        Write("repo/.editorconfig", "root = true\n[*]\nindent_size = 2\nindent_style = space\n[*.cs]\nindent_size = 4\n");
        Write("repo/src/.editorconfig", "[*.cs]\nindent_style = tab\n");
        var properties = new EditorConfigReader().PropertiesFor(Path.Combine(_top, "repo/src/A.cs"));
        Assert.Equal("4", properties["indent_size"]);
        Assert.Equal("tab", properties["indent_style"]);
    }

    [Fact]
    public void Stops_at_the_root()
    {
        Write(".editorconfig", "[*]\ntab_width = 7\n");
        Write("repo/.editorconfig", "root = true\n[*]\nindent_size = 2\n");
        var properties = new EditorConfigReader().PropertiesFor(Path.Combine(_top, "repo/src/A.cs"));
        Assert.False(properties.ContainsKey("tab_width"));
    }

    [Fact]
    public void Globs_with_a_slash_are_from_the_files_folder()
    {
        Write("repo/.editorconfig", "root = true\n[src/*.cs]\nindent_size = 3\n");
        var reader = new EditorConfigReader();
        Assert.Equal("3", reader.PropertiesFor(Path.Combine(_top, "repo/src/A.cs"))["indent_size"]);
        Assert.Empty(reader.PropertiesFor(Path.Combine(_top, "repo/A.cs")));
    }

    [Fact]
    public void Unset_removes_a_property()
    {
        Write("repo/.editorconfig", "root = true\n[*]\nindent_size = 2\n[*.md]\nindent_size = unset\n");
        Assert.Empty(new EditorConfigReader().PropertiesFor(Path.Combine(_top, "repo/README.md")));
    }

    [Fact]
    public void Reads_the_file_again_when_it_changes()
    {
        var path = Write("repo/.editorconfig", "root = true\n[*]\nindent_size = 2\n");
        var reader = new EditorConfigReader();
        var file = Path.Combine(_top, "repo/A.cs");
        Assert.Equal("2", reader.PropertiesFor(file)["indent_size"]);
        File.WriteAllText(path, "root = true\n[*]\nindent_size = 8\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        Assert.Equal("8", reader.PropertiesFor(file)["indent_size"]);
    }
}

public sealed class IndentOptionsTests
{
    private static readonly Dictionary<string, string> None = [];
    private const string TwoSpaces = "class A\n{\n  int x;\n  void M()\n  {\n    y();\n  }\n}";
    private const string Tabbed = "class A\n{\n\tint x;\n}";

    [Fact]
    public void Settings_when_nothing_else_says()
        => Assert.Equal(new IndentOptions(true, 3, IndentSource.Settings), IndentOptions.Resolve(None, "no indent", true, true, 3));

    [Fact]
    public void The_files_own_spaces_when_detecting()
        => Assert.Equal(new IndentOptions(false, 2, IndentSource.Detected), IndentOptions.Resolve(None, TwoSpaces, true, false, 4));

    [Fact]
    public void Tabs_detected_keep_the_settings_width()
        => Assert.Equal(new IndentOptions(true, 6, IndentSource.Detected), IndentOptions.Resolve(None, Tabbed, true, false, 6));

    [Fact]
    public void Not_detecting_ignores_the_file()
        => Assert.Equal(new IndentOptions(false, 4, IndentSource.Settings), IndentOptions.Resolve(None, Tabbed, false, false, 4));

    [Fact]
    public void EditorConfig_beats_the_file()
    {
        var config = new Dictionary<string, string> { ["indent_style"] = "space", ["indent_size"] = "4" };
        Assert.Equal(new IndentOptions(false, 4, IndentSource.EditorConfig), IndentOptions.Resolve(config, Tabbed, true, true, 2));
    }

    [Fact]
    public void EditorConfig_size_alone_takes_tabs_or_spaces_from_the_file()
    {
        var config = new Dictionary<string, string> { ["indent_size"] = "8" };
        Assert.Equal(new IndentOptions(true, 8, IndentSource.EditorConfig), IndentOptions.Resolve(config, Tabbed, true, false, 4));
    }

    [Fact]
    public void Tabs_use_tab_width_and_indent_size_tab_uses_it_too()
    {
        var tabs = new Dictionary<string, string> { ["indent_style"] = "tab", ["indent_size"] = "2", ["tab_width"] = "8" };
        Assert.Equal(8, IndentOptions.Resolve(tabs, "", true, false, 4).Size);
        var sized = new Dictionary<string, string> { ["indent_style"] = "space", ["indent_size"] = "tab", ["tab_width"] = "3" };
        Assert.Equal(new IndentOptions(false, 3, IndentSource.EditorConfig), IndentOptions.Resolve(sized, "", true, false, 4));
    }

    [Fact]
    public void Silly_sizes_are_ignored()
    {
        var config = new Dictionary<string, string> { ["indent_size"] = "0" };
        Assert.Equal(new IndentOptions(false, 4, IndentSource.Settings), IndentOptions.Resolve(config, "", true, false, 4));
    }
}

public sealed class IndentDetectionTests
{
    [Theory]
    [InlineData("class A\n{\n    int x;\n        int y;\n}", false, 4)]
    [InlineData("<a>\n  <b>\n    <c/>\n  </b>\n</a>", false, 2)]
    [InlineData("class A\n{\n\tint x;\n}", true, null)]
    [InlineData("a\n    \nb", null, null)]                               // a line of only spaces says nothing
    [InlineData("/**\n * doc\n */\nclass A\n{\n    int x;\n}", false, 4)]  // the comment's one-space steps don't count
    [InlineData("no indent at all", null, null)]
    public void Finds_tabs_or_the_space_size(string text, bool? tabs, int? size)
    {
        var found = IndentDetection.Detect(text);
        Assert.Equal(tabs, found?.UsesTabs);
        Assert.Equal(size, found?.SpaceSize);
    }
}
