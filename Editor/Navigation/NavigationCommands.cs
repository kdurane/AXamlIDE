using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Editor;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Workspace;
using AXamlIDE.Services.Xaml;
using CommunityToolkit.Mvvm.Messaging;
using ICSharpCode.Decompiler;
using static AXamlIDE.Services.Lsp.LspHelpers;

namespace AXamlIDE.Editor.Navigation;

/// <summary>
/// The user-invokable navigation commands: Go to Definition, Find References, Rename,
/// Go to Symbol and Quick Open. Reaches the rest of the app only through
/// ctx.Documents (IDocumentHost), ctx.Status (a message) and the dialog service.
/// </summary>
public sealed partial class NavigationCommands(EditorContext ctx, IDialogService dialogs, WorkspaceEditService edits,
    NavigationService navigator, Services.Workspace.WorkspaceModel workspace)
{
    // ------------------------------------------------------------ quick open

    public async Task QuickOpenAsync()
    {
        try
        {
            var files = await ctx.Documents.GetWorkspaceFilesAsync();
            if (files.Count == 0)
            {
                ctx.Status("No workspace files are available to open.");
                return;
            }

            var selectedPath = await dialogs.ShowQuickOpenDialogAsync(files);
            if (selectedPath is null)
                return;

            ctx.Documents.OpenAndActivate(selectedPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ctx.Status($"Quick Open failed: {ex.Message}");
        }
    }

    // --------------------------------------------------------- go to symbol

    public async Task SearchWorkspaceSymbolsAsync()
    {
        if (!TryGetActiveLanguageClient(out _, out var client))
            return;
        if (!client.SupportsWorkspaceSymbols)
        {
            ctx.Status("The active language server does not support workspace symbols.");
            return;
        }

        var query = await dialogs.PromptForTextAsync("Go to Symbol", "Search types and members...", "Search");
        if (string.IsNullOrWhiteSpace(query))
            return;

        try
        {
            var symbols = await client.WorkspaceSymbolsAsync(query);
            if (symbols.Count == 0)
            {
                ctx.Status("No matching workspace symbols.");
                return;
            }

            var selected = await dialogs.PickLocationAsync(
                "Workspace Symbols",
                symbols,
                symbol => string.IsNullOrEmpty(symbol.ContainerName)
                    ? symbol.Name ?? "(unnamed symbol)"
                    : $"{symbol.Name}  —  {symbol.ContainerName}");
            if (selected is not null)
                await GoToAsync(client, selected);
        }
        catch (Exception ex)
        {
            ctx.Status($"Workspace symbol search failed: {ex.Message}");
        }
    }

    // ------------------------------------------------------ go to definition

    public async Task GoToDefinitionAsync()
    {
        if (ctx.Active is { } active
            && FileKinds.IsAxaml(active.Path))
        {
            await GoToXamlDefinitionAsync(active);
            return;
        }

        if (!TryGetActiveLanguageClient(out var document, out var client))
            return;
        if (!client.SupportsDefinition)
        {
            ctx.Status("The active language server does not support Go to Definition.");
            return;
        }

        try
        {
            var (line, character) = CurrentLspPosition();
            var locations = await client.DefinitionAsync(document.Uri, line, character);
            if (!ctx.Settings.Features.NavigateToGeneratedCode)
                locations = await WrittenDefinitionsAsync(client, document, locations);
            await NavigateToLocationsAsync(client, "Go to Definition", locations);
        }
        catch (Exception ex)
        {
            ctx.Status($"Go to Definition failed: {ex.Message}");
        }
    }

    /// <summary>
    /// F12 in AXAML. On a binding path ({Binding Run.StartupProjects}): the bound view-model property, in its C#
    /// source (asked of the C# language server), or decompiled when it isn't in the workspace. On a prefixed type
    /// (x:DataType="vm:MainViewModel", &lt;local:MyControl&gt;, {x:Type vm:Item}): its C# source. Elsewhere: the
    /// element's type, decompiled.
    /// </summary>
    private async Task GoToXamlDefinitionAsync(OpenDocument document)
    {
        try
        {
            var text = document.Document.Text;
            var offset = ctx.Editor.CaretOffset;
            if (await ctx.Xaml.GetBindingTargetAsync(document.Path, text, offset) is { } binding)
            {
                if (await GoToSourcePropertyAsync(binding))
                    return;
                if (binding.Compiled is { } compiled && await ctx.Xaml.DecompileAsync(compiled) is { } decompiled)
                {
                    ctx.Documents.Activate(ctx.Documents.OpenReadOnly(decompiled.Path, decompiled.Text, LanguageIds.CSharp));
                    ctx.Status($"{binding.Owner}.{binding.Property} isn't in the workspace: opened {decompiled.TypeFullName} decompiled (read-only).");
                    return;
                }
                ctx.Status($"Couldn't find {binding.Owner}.{binding.Property}.");
                return;
            }

            if (XamlTypeReference.At(text, offset) is { } type)
            {
                var (client, declarations) = await XamlTypeSymbols.FindAsync(ctx.Languages, type, ctx.Documents.GetWorkspaceFilesAsync);
                if (declarations.Count > 0)
                {
                    await NavigateToLocationsAsync(client, "Go to Definition", declarations);
                    return;
                }
                if (!type.InTag)
                {
                    ctx.Status($"Couldn't find {type.FullName} in the workspace.");
                    return;
                }
            }

            // A URL xmlns (xmlns:nidea="https://...", mapped by [XmlnsDefinition]) or an element without a prefix: the
            // compiled metadata says which type it is. Its source when the workspace has it, else decompiled.
            if (await ctx.Xaml.GetNavigationTargetAsync(document.Path, text, offset) is not { } target)
            {
                ctx.Status("No resolvable AXAML type at the caret.");
                return;
            }
            var targetType = XamlTypeReference.FromFullName(target.TypeFullName, inTag: true);
            if (targetType.ClrNamespace.Length > 0)
            {
                var (sourceClient, sources) = await XamlTypeSymbols.FindAsync(ctx.Languages, targetType, ctx.Documents.GetWorkspaceFilesAsync);
                if (sources.Count > 0)
                {
                    await NavigateToLocationsAsync(sourceClient, "Go to Definition", sources);
                    return;
                }
            }

            if (await ctx.Xaml.DecompileAsync(target) is not { } source)
            {
                ctx.Status($"Couldn't decompile {target.TypeFullName}.");
                return;
            }

            var decompiledDocument = ctx.Documents.OpenReadOnly(source.Path, source.Text, LanguageIds.CSharp);
            ctx.Documents.Activate(decompiledDocument);
            ctx.Status($"Opened decompiled source for {source.TypeFullName} (read-only).");
        }
        catch (Exception ex) when (ex is DecompilerException or IOException or UnauthorizedAccessException
                                       or InvalidOperationException or ArgumentException
                                       or BadImageFormatException or NotSupportedException)
        {
            ctx.Status($"AXAML type navigation failed: {ex.Message}");
        }
    }

    /// <summary>The bound property's declaration in the workspace's C#; false when it isn't there.</summary>
    private async Task<bool> GoToSourcePropertyAsync(XamlCompletionService.BindingTarget binding)
    {
        if (await BindingSymbols.FindAsync(ctx.Languages, binding) is not (var client, var declarations))
            return false;
        await NavigateToLocationsAsync(client, "Go to Definition", declarations);
        return true;
    }

    // ------------------------------------------------------- find references

    public async Task FindReferencesAsync()
    {
        if (ctx.Active is { LanguageId: LanguageIds.Axaml } xaml)
        {
            await FindXamlReferencesAsync(xaml);
            return;
        }
        if (!TryGetActiveLanguageClient(out var document, out var client))
            return;
        if (!client.SupportsReferences)
        {
            ctx.Status("The active language server does not support Find All References.");
            return;
        }

        try
        {
            var (line, character) = CurrentLspPosition();
            var locations = await client.ReferencesAsync(document.Uri, line, character);
            if (document.LanguageId == LanguageIds.CSharp)
                locations = [.. locations, .. await XamlUsesOfCSharpSymbolAsync(client, document, line, character)];
            await NavigateToLocationsAsync(client, "Find All References", WithoutGeneratedCode(locations));
        }
        catch (Exception ex)
        {
            ctx.Status($"Find All References failed: {ex.Message}");
        }
    }

    private async Task NavigateToLocationsAsync(LspClient? client, string title, IReadOnlyList<LspLocation> locations)
    {
        if (locations.Count == 0)
        {
            ctx.Status($"No results for {title}.");
            return;
        }

        var selected = locations.Count == 1
            ? locations[0]
            : await dialogs.PickLocationAsync(title, locations, location => FormatLocation(location, workspace.RootDirectory));
        if (selected is not null)
            await GoToAsync(client, selected);
    }

    /// <summary>
    /// The references a person wrote: generated code goes, unless that's all there is or Settings > Text Editor >
    /// "Go to source-generated code" is on.
    /// </summary>
    private IReadOnlyList<LspLocation> WithoutGeneratedCode(IReadOnlyList<LspLocation> locations)
    {
        if (ctx.Settings.Features.NavigateToGeneratedCode)
            return locations;
        var written = locations.Where(location => !IsGeneratedCode(location.Uri)).ToList();
        return written.Count > 0 ? written : locations;
    }

    /// <summary>
    /// F12's targets without generated code: the written ones when there are some (a partial member's own half);
    /// when it was all generated, what it was generated from (GeneratedCodeSource); else the generated code after all.
    /// </summary>
    private async Task<IReadOnlyList<LspLocation>> WrittenDefinitionsAsync(LspClient client, OpenDocument document, IReadOnlyList<LspLocation> locations)
    {
        var written = locations.Where(location => !IsGeneratedCode(location.Uri)).ToList();
        if (written.Count > 0 || locations.Count == 0)
            return written.Count > 0 ? written : locations;
        try
        {
            var source = await GeneratedCodeSource.WrittenSourceAsync(client, locations[0], IdentifierAtCaret(document));
            return source.Count > 0 ? source : locations;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return locations;
        }
    }

    /// <summary>A file location, or source-generated code (its text asked of the server that reported it).</summary>
    private async Task GoToAsync(LspClient? client, LspLocation location)
    {
        if (!IsSourceGenerated(location.Uri))
        {
            navigator.ToLocation(location);
            return;
        }
        if (client is not null && await client.SourceGeneratedTextAsync(location.Uri) is { } text)
            navigator.ToGeneratedLocation(location, text);
        else
            ctx.Status($"Couldn't get the source-generated {SourceGeneratedName(location.Uri)}.");
    }

    // ---------------------------------------------------------------- rename

    /// <summary>
    /// Rename the C# symbol at the caret and every reference to it (through Roslyn), after showing the changes.
    /// Roslyn's edits outside C# files are dropped. Renaming a type also renames it in the workspace's .axaml, as
    /// Rider does: its prefixed uses (&lt;local:Foo&gt;, x:DataType="vm:Foo", local|Foo) and, for a view's class, the
    /// view's x:Class; and renaming the type a file is named after offers to rename the file (Foo.cs, or Foo.axaml
    /// with its code-behind), as in Visual Studio. Other XAML (binding paths) isn't touched.
    /// </summary>
    public async Task RenameSymbolAsync()
    {
        if (ctx.Active is { } active && active.LanguageId != LanguageIds.CSharp)
        {
            ctx.Status("Rename works in C# files; renaming a type there renames its uses in XAML too.");
            return;
        }
        if (!TryGetActiveLanguageClient(out var document, out var client))
            return;
        if (!client.SupportsRename)
        {
            ctx.Status("The active language server does not support Rename Symbol.");
            return;
        }

        // Nothing renameable here (a keyword, a literal, a framework type): say so before asking for a name.
        if (client.SupportsPrepareRename)
        {
            try
            {
                var (prepareLine, prepareCharacter) = CurrentLspPosition();
                if (await client.PrepareRenameAsync(document.Uri, prepareLine, prepareCharacter) is null)
                {
                    ctx.Status("There's nothing to rename at the caret.");
                    return;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The server couldn't say: ask for a name anyway, and let rename itself report it.
            }
        }

        var current = IdentifierAtCaret(document);
        var newName = await dialogs.PromptForTextAsync(
            current.Length > 0 ? $"Rename '{current}'" : "Rename Symbol", "Enter the new symbol name...", "Rename", current);
        if (string.IsNullOrWhiteSpace(newName) || newName == current)
            return;
        newName = newName.Trim();

        try
        {
            var (line, character) = CurrentLspPosition();
            var edit = await client.RenameAsync(document.Uri, line, character, newName);
            var replacements = ParseWorkspaceEdit(edit);
            foreach (var uri in replacements.Keys.Where(uri => !FileKinds.IsCSharp(uri)).ToList())
                replacements.Remove(uri);   // C# files only
            if (replacements.Count == 0)
            {
                ctx.Status("The language server returned no rename changes.");
                return;
            }

            // The type this file is named after (the caret may be on any use of it in the file).
            var namesFile = TypeFileRename.TypeNameOf(document.Path) == current
                            && TypeFileRename.FindType(await client.DocumentSymbolsAsync(document.Uri), current) is not null;
            var fileToRename = namesFile ? TypeFileRename.FileToRename(document.Path) : null;
            var view = fileToRename != document.Path ? fileToRename : null;   // Foo.axaml, for a class in Foo.axaml.cs
            var ns = await XamlNamespaceOfTypeAsync(client, document, line, character);
            var xaml = await edits.XamlTypeRenameEditsAsync(view, ns, current, newName);
            foreach (var (path, xamlEdits) in xaml)
                replacements[path] = xamlEdits;

            var fileRename = fileToRename is null ? null
                : $"{Path.GetFileName(fileToRename)} to {TypeFileRename.RenamedFileName(fileToRename, newName)}";
            var choice = await dialogs.ConfirmRenameAsync(replacements, fileRename);
            if (choice == RenameChoice.Cancel)
                return;

            // Again: the .axaml may have been edited while the dialog was up.
            foreach (var path in xaml.Keys)
                replacements.Remove(path);
            foreach (var (path, xamlEdits) in await edits.XamlTypeRenameEditsAsync(view, ns, current, newName))
                replacements[path] = xamlEdits;
            edits.Apply(replacements);
            ctx.Status($"Applied rename changes in {replacements.Count} file(s). Review and save the modified documents.");
            if (choice == RenameChoice.RenameWithFile && fileToRename is not null)
                ctx.Messenger.Send(new RenameFileMessage(fileToRename, TypeFileRename.RenamedFileName(fileToRename, newName)));
        }
        catch (Exception ex)
        {
            ctx.Status($"Rename failed: {ex.Message}");
        }
    }

    /// <summary>
    /// When the symbol at the position is a type XAML can name with a prefix (found where Go to Definition lands),
    /// its namespace; else null.
    /// </summary>
    private async Task<string?> XamlNamespaceOfTypeAsync(LspClient client, OpenDocument document, int line, int character)
    {
        try
        {
            foreach (var definition in await client.DefinitionAsync(document.Uri, line, character))
            {
                if (FileUris.ToPath(definition.Uri) is not { } path || !FileKinds.IsCSharp(path))
                    continue;
                var text = ctx.Documents.Find(path)?.Document.Text ?? (File.Exists(path) ? await File.ReadAllTextAsync(path) : null);
                if (text is null)
                    continue;
                var symbols = await client.DocumentSymbolsAsync(definition.Uri);
                if (TypeFileRename.TypeAt(symbols, definition.Range) is { } type)
                    return TypeFileRename.XamlNamespaceOf(text, symbols, type);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // No definition (or the server can't say): then it's a C# rename only.
        }
        return null;
    }

    // --------------------------------------------------------------- helpers

    /// <summary>The C# identifier the caret is in (or just after), or "".</summary>
    private string IdentifierAtCaret(OpenDocument document)
    {
        var text = document.Document;
        var caret = Math.Clamp(ctx.Editor.CaretOffset, 0, text.TextLength);
        var start = caret;
        while (start > 0 && IsIdentifierChar(text.GetCharAt(start - 1)))
            start--;
        var end = caret;
        while (end < text.TextLength && IsIdentifierChar(text.GetCharAt(end)))
            end++;
        return text.GetText(start, end - start).TrimStart('@');

        static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '@';
    }

    private bool TryGetActiveLanguageClient(out OpenDocument document, out LspClient client)
    {
        if (ctx.Active is { } active && ctx.Languages.ConnectionFor(active) is { } connection)
        {
            connection.Sync.Flush();
            document = active;
            client = connection.Client;
            return true;
        }

        document = null!;
        client = null!;
        ctx.Status("Open a supported source document and wait for its language server before using symbol navigation.");
        return false;
    }

    private (int Line, int Character) CurrentLspPosition()
    {
        var editor = ctx.Editor;
        var location = editor.Document.GetLocation(editor.CaretOffset);
        return (location.Line - 1, location.Column - 1);
    }
}
