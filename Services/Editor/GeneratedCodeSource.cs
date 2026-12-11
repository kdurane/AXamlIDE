using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Services.Editor;

/// <summary>
/// Where the code behind a source-generated member was written, for Go to Definition when Settings > Text Editor >
/// "Go to source-generated code" is off: CommunityToolkit.Mvvm's SaveCommand was written as a [RelayCommand] method
/// (Save or SaveAsync), its Title as an [ObservableProperty] field (_title, title or m_title).
/// </summary>
public static class GeneratedCodeSource
{
    /// <summary>
    /// The written declarations behind <paramref name="memberName"/>, generated at <paramref name="generated"/>. Empty
    /// when it isn't one of those (or the server can't say): then the generated code is all there is.
    /// </summary>
    public static async Task<IReadOnlyList<LspLocation>> WrittenSourceAsync(LspClient client, LspLocation generated, string memberName)
    {
        if (memberName.Length == 0 || !client.SupportsWorkspaceSymbols)
            return [];

        // The generated member's type, from the server's symbol for it.
        var named = (await client.WorkspaceSymbolsAsync(memberName)).Where(symbol => symbol.Name == memberName).ToList();
        var container = TypeName((named.FirstOrDefault(symbol => symbol.Uri == generated.Uri)
                                  ?? named.FirstOrDefault(symbol => LspHelpers.IsGeneratedCode(symbol.Uri)))?.ContainerName);
        if (container.Length == 0)
            return [];

        var isCommand = memberName.EndsWith("Command", StringComparison.Ordinal) && memberName != "Command";
        var query = isCommand ? memberName[..^"Command".Length] : CamelCase(memberName);
        if (query.Length == 0)
            return [];
        return [.. (await client.WorkspaceSymbolsAsync(query))
            .Where(symbol => !LspHelpers.IsGeneratedCode(symbol.Uri) && TypeName(symbol.ContainerName) == container)
            .Where(symbol => isCommand
                ? symbol.Kind == LspSymbolKind.Method && CSharpBindingSource.GeneratedCommandName(MethodName(symbol.Name)) == memberName
                : symbol.Kind == LspSymbolKind.Field && CSharpBindingSource.GeneratedPropertyName(symbol.Name ?? "") == memberName)];
    }

    private static string CamelCase(string name) => name.Length == 0 ? "" : char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>"Save(int)" gives "Save".</summary>
    private static string MethodName(string? name)
        => name is null ? "" : name.IndexOf('(') is var paren and > 0 ? name[..paren] : name;

    /// <summary>
    /// Roslyn names a symbol's container with extras ("MainViewModel (project App (net10.0))", sometimes "in ..."):
    /// the type is the first word.
    /// </summary>
    private static string TypeName(string? container)
    {
        if (container is null)
            return "";
        var text = container.Trim();
        if (text.StartsWith("in ", StringComparison.Ordinal))
            text = text[3..].TrimStart();
        var space = text.IndexOf(' ');
        return space < 0 ? text : text[..space];
    }
}
