using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AXamlIDE.Services.Lsp;

namespace AXamlIDE.Editor.Navigation;

/// <summary>Go to Implementation (Ctrl+F12) and Go to Type Definition, as in Visual Studio and VS Code.</summary>
public sealed partial class NavigationCommands
{
    /// <summary>
    /// From an interface or abstract member (or a type) to what implements or overrides it; from a class's member, to
    /// itself and its overrides. One result goes straight there, several give a list.
    /// </summary>
    public Task GoToImplementationAsync()
        => GoToCSharpLocationsAsync("Go to Implementation", client => client.SupportsImplementation,
            (client, uri, line, character) => client.ImplementationAsync(uri, line, character));

    /// <summary>From a variable, parameter, field or property to the declaration of its type.</summary>
    public Task GoToTypeDefinitionAsync()
        => GoToCSharpLocationsAsync("Go to Type Definition", client => client.SupportsTypeDefinition,
            (client, uri, line, character) => client.TypeDefinitionAsync(uri, line, character));

    private async Task GoToCSharpLocationsAsync(
        string title, Func<LspClient, bool> supported, Func<LspClient, string, int, int, Task<IReadOnlyList<LspLocation>>> ask)
    {
        if (ctx.Active is { LanguageId: not LanguageIds.CSharp })
        {
            ctx.Status($"{title} works in C# files.");
            return;
        }
        if (!TryGetActiveLanguageClient(out var document, out var client))
            return;
        if (!supported(client))
        {
            ctx.Status($"The active language server does not support {title}.");
            return;
        }

        try
        {
            var (line, character) = CurrentLspPosition();
            var locations = await ask(client, document.Uri, line, character);
            await NavigateToLocationsAsync(client, title, WithoutGeneratedCode(locations));
        }
        catch (Exception ex)
        {
            ctx.Status($"{title} failed: {ex.Message}");
        }
    }
}
