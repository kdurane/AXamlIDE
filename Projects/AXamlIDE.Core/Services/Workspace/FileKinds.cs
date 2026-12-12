using System;

namespace AXamlIDE.Services.Workspace;

/// <summary>What kind of file a path is, by its extension (any case): the one place these checks live.</summary>
public static class FileKinds
{
    /// <summary>An Avalonia XAML file (.axaml).</summary>
    public static bool IsAxaml(string? path) => Has(path, ".axaml");

    /// <summary>A C# source file (.cs; an .axaml file's code-behind is one too).</summary>
    public static bool IsCSharp(string? path) => Has(path, ".cs");

    /// <summary>A C# project file (.csproj).</summary>
    public static bool IsProject(string? path) => Has(path, ".csproj");

    /// <summary>A solution file (.sln or .slnx).</summary>
    public static bool IsSolution(string? path) => Has(path, ".sln") || Has(path, ".slnx");

    /// <summary>A file the XAML and C# tooling reads as code: .cs or .axaml.</summary>
    public static bool IsCode(string? path) => IsCSharp(path) || IsAxaml(path);

    private static bool Has(string? path, string extension)
        => path is not null && path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
}
