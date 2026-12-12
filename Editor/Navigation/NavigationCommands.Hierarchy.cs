using System;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Services.Lsp;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.Editor.Navigation;

/// <summary>View Call Hierarchy (VS's Ctrl+K, Ctrl+T) and View Type Hierarchy: the Hierarchy panel, from the caret.</summary>
public sealed partial class NavigationCommands
{
    public async Task ShowHierarchyAsync(HierarchyKind kind)
    {
        var calls = kind is HierarchyKind.Callers or HierarchyKind.Callees;
        var title = calls ? "Call Hierarchy" : "Type Hierarchy";
        if (ctx.Active is { LanguageId: not LanguageIds.CSharp })
        {
            ctx.Status($"{title} works in C# files.");
            return;
        }
        if (!TryGetActiveLanguageClient(out var document, out var client))
            return;
        if (calls ? !client.SupportsCallHierarchy : !client.SupportsTypeHierarchy)
        {
            ctx.Status($"The active language server does not support {title}.");
            return;
        }

        try
        {
            var (line, character) = CurrentLspPosition();
            var items = calls
                ? await client.PrepareCallHierarchyAsync(document.Uri, line, character)
                : await client.PrepareTypeHierarchyAsync(document.Uri, line, character);
            if (items.Count == 0)
            {
                ctx.Status(calls ? "Put the caret on a method, property, constructor or event for its call hierarchy."
                                 : "Put the caret on a class, struct, interface or record for its type hierarchy.");
                return;
            }
            ctx.Messenger.Send(new ShowHierarchyMessage(client, items[0], kind));
        }
        catch (Exception ex)
        {
            ctx.Status($"{title} failed: {ex.Message}");
        }
    }
}
