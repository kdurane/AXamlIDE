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
    NavigationService navigator)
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
            && active.Path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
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

            var source = await ctx.Xaml.DecompileTypeAsync(document.Path, text, offset);
            if (source is null)
            {
                ctx.Status("No resolvable AXAML type at the caret.");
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
            await NavigateToLocationsAsync(client, "Find All References", locations);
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
            : await dialogs.PickLocationAsync(title, locations, FormatLocation);
        if (selected is not null)
            await GoToAsync(client, selected);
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
    /// C# only, as in other IDEs: XAML isn't touched (renaming there causes more trouble than it saves); the
    /// next build reports any XAML that still uses the old name. Two exceptions, as in Visual Studio: renaming the
    /// type a file is named after offers to rename the file (Foo.cs, or Foo.axaml with its code-behind), and a
    /// view's x:Class follows its code-behind class, or the view's generated partial class keeps the old name.
    /// </summary>
    public async Task RenameSymbolAsync()
    {
        if (ctx.Active is { } active && active.LanguageId != LanguageIds.CSharp)
        {
            ctx.Status("Rename works in C# files; XAML that uses the name is reported by the next build.");
            return;
        }
        if (!TryGetActiveLanguageClient(out var document, out var client))
            return;
        if (!client.SupportsRename)
        {
            ctx.Status("The active language server does not support Rename Symbol.");
            return;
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
            foreach (var uri in replacements.Keys.Where(uri => !uri.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToList())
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
            if (view is not null && XClassEdit(view, current, newName) is { } xClass)
                replacements[view] = [xClass];

            var fileRename = fileToRename is null ? null
                : $"{Path.GetFileName(fileToRename)} to {TypeFileRename.RenamedFileName(fileToRename, newName)}";
            var choice = await dialogs.ConfirmRenameAsync(replacements, fileRename);
            if (choice == RenameChoice.Cancel)
                return;

            if (view is not null && XClassEdit(view, current, newName) is { } latest)
                replacements[view] = [latest];   // again: the view may have been edited while the dialog was up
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

    /// <summary>The x:Class change in <paramref name="view"/> (its text as open, or on disk), as an LSP edit.</summary>
    private (LspRange Range, string NewText)? XClassEdit(string view, string oldName, string newName)
    {
        var text = ctx.Documents.Find(view)?.Document is { } open ? open.Text : File.Exists(view) ? File.ReadAllText(view) : null;
        return text is null ? null : TypeFileRename.XClassLspEdit(text, oldName, newName);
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
