using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Models;
using AXamlIDE.Services.Editor;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Xaml;

namespace AXamlIDE.Editor.Navigation;

/// <summary>
/// Find All References into AXAML, as Rider does it. Started in AXAML, on a binding path: the bound property's uses in C#
/// (asked of the C# server) and the bindings to it in the workspace's .axaml files (each one resolved, so another
/// type's property of the same name isn't counted). On a type (x:DataType="vm:Main", &lt;local:MyControl&gt;): its
/// references in C#. Started in C# on a property: its C# references and the bindings to it (XamlUsesOfCSharpSymbolAsync).
/// </summary>
public sealed partial class NavigationCommands
{
    private const string FindReferencesTitle = "Find All References";

    private async Task FindXamlReferencesAsync(OpenDocument document)
    {
        try
        {
            var text = document.Document.Text;
            var offset = ctx.Editor.CaretOffset;
            if (await ctx.Xaml.GetBindingTargetAsync(document.Path, text, offset) is { } binding)
            {
                var locations = new List<LspLocation>();
                LspClient? client = null;
                if (await BindingSymbols.PropertyDeclarationsAsync(ctx.Languages, binding) is var (found, declarations))
                {
                    client = found;
                    locations.AddRange(await ReferencesAtAsync(found, declarations));
                }
                locations.AddRange(await XamlBindingUsesAsync(
                    binding.Property, found => found.DeclaringFullName == binding.DeclaringFullName));
                await NavigateToLocationsAsync(client, FindReferencesTitle, WithoutGeneratedCode(Distinct(locations)));
                return;
            }

            if (XamlTypeReference.At(text, offset) is { } type)
            {
                var (client, declarations) = await XamlTypeSymbols.FindAsync(ctx.Languages, type, ctx.Documents.GetWorkspaceFilesAsync);
                if (client is null || declarations.Count == 0)
                {
                    ctx.Status($"Couldn't find {type.FullName} in the workspace's C#.");
                    return;
                }
                await NavigateToLocationsAsync(client, FindReferencesTitle, WithoutGeneratedCode(Distinct(await ReferencesAtAsync(client, [declarations[0]]))));
                return;
            }

            ctx.Status("In AXAML, Find All References works on a binding path or a type name.");
        }
        catch (Exception ex)
        {
            ctx.Status($"Find All References failed: {ex.Message}");
        }
    }

    /// <summary>The C# server's references to the symbol declared at each location (declarations included).</summary>
    private static async Task<List<LspLocation>> ReferencesAtAsync(LspClient client, IReadOnlyList<LspLocation> declarations)
    {
        var locations = new List<LspLocation>();
        if (!client.SupportsReferences)
            return locations;
        foreach (var declaration in declarations)
        {
            try
            {
                locations.AddRange(await client.ReferencesAsync(declaration.Uri, declaration.Range.StartLine, declaration.Range.StartChar));
            }
            catch (Exception)
            {
                // A generated declaration the server can't answer for: the others still count.
            }
        }
        return locations;
    }

    /// <summary>
    /// The bindings in the workspace's .axaml files (open ones as edited) to a property named
    /// <paramref name="property"/>: each place the name appears inside a binding path, resolved as F12 would resolve
    /// it, and kept when <paramref name="isTheProperty"/> says it's the one (declared by the same type, so another
    /// class's property of the same name isn't counted).
    /// </summary>
    private async Task<List<LspLocation>> XamlBindingUsesAsync(
        string property, Func<XamlCompletionService.BindingTarget, bool> isTheProperty)
    {
        var uses = new List<LspLocation>();
        var files = (await ctx.Documents.GetWorkspaceFilesAsync())
            .Where(path => path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase));
        foreach (var path in files)
        {
            var text = ctx.Documents.Find(path)?.Document.Text ?? (File.Exists(path) ? await File.ReadAllTextAsync(path) : null);
            if (text is null)
                continue;
            for (var at = text.IndexOf(property, StringComparison.Ordinal); at >= 0;
                 at = text.IndexOf(property, at + property.Length, StringComparison.Ordinal))
            {
                if (!IsWholeName(text, at, property.Length)
                    || BindingPathLocator.Find(text, at) is not { } binding || binding.SegmentStart != at
                    || await ctx.Xaml.GetBindingTargetAsync(path, text, at) is not { } found
                    || found.Property != property || !isTheProperty(found))
                    continue;
                uses.Add(new LspLocation(FileUris.FromPath(path), RangeOf(text, at, property.Length)));
            }
        }
        return uses;
    }

    /// <summary>
    /// Find All References started in C#, on a property (or an [ObservableProperty] field): the bindings to it in
    /// the workspace's AXAML, as Visual Studio and Rider list them with the C# uses. Empty for anything else, or
    /// when the C# server can't say where the symbol is declared.
    /// </summary>
    private async Task<List<LspLocation>> XamlUsesOfCSharpSymbolAsync(LspClient client, OpenDocument document, int line, int character)
    {
        try
        {
            foreach (var definition in await client.DefinitionAsync(document.Uri, line, character))
            {
                if (FileUris.ToPath(definition.Uri) is not { } path || !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    continue;
                var text = ctx.Documents.Find(path)?.Document.Text ?? (File.Exists(path) ? await File.ReadAllTextAsync(path) : null);
                if (text is null)
                    continue;
                if (CSharpBindingSource.At(text, await client.DocumentSymbolsAsync(definition.Uri), definition.Range) is { } source)
                    return await XamlBindingUsesAsync(source.Property, found => source.IsDeclaredBy(found.DeclaringFullName));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // No definition, or the server can't say: the C# references still show.
        }
        return [];
    }

    private static bool IsWholeName(string text, int at, int length)
        => (at == 0 || !IsNameChar(text[at - 1])) && (at + length >= text.Length || !IsNameChar(text[at + length]));

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>An LSP range (0-based lines and characters) for a span of text.</summary>
    private static LspRange RangeOf(string text, int offset, int length)
    {
        var line = 0;
        var lineStart = 0;
        for (var i = 0; i < offset; i++)
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        return new LspRange(line, offset - lineStart, line, offset - lineStart + length);
    }

    /// <summary>Each place once (the same reference can come from more than one declaration).</summary>
    private static List<LspLocation> Distinct(IEnumerable<LspLocation> locations)
        => [.. locations.DistinctBy(location => (location.Uri, location.Range.StartLine, location.Range.StartChar))];
}
