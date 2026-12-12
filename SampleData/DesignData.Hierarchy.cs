using System;
using System.Text.Json;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Services.Lsp;
using AXamlIDE.ViewModels;

namespace AXamlIDE.SampleData;

/// <summary>The Hierarchy panel showing who calls the Contoso sample's OrderService.PlaceOrder.</summary>
public static partial class DesignData
{
    public static HierarchyViewModel Hierarchy => LazyHierarchy.Value;

    private static readonly Lazy<HierarchyViewModel> LazyHierarchy = new(() =>
    {
        var hierarchy = Get<HierarchyViewModel>();
        LspHierarchyItem Item(string name, int kind, string detail, string file, int line)
            => new(name, kind, detail, new Uri(SamplePath(file)).AbsoluteUri, new LspRange(line, 4, line + 8, 5),
                new LspRange(line, 16, line, 16 + name.Length), default(JsonElement));
        HierarchyNode Caller(LspHierarchyItem item, params (int Line, string Text)[] sites)
            => new(item, item.Uri, [.. Array.ConvertAll(sites, site => new HierarchyCallSite(new LspRange(site.Line - 1, 8, site.Line - 1, 20), site.Text))],
                _ => Task.CompletedTask);

        hierarchy.ShowForDesign(
            Item("PlaceOrder(Order order)", 6, "Contoso.Core.OrderService", "Contoso.Core/OrderService.cs", 20),
            HierarchyKind.Callers,
            Caller(Item("SubmitAsync()", 6, "Contoso.App.ViewModels.OrdersViewModel", "Contoso.App/ViewModels/OrdersViewModel.cs", 70),
                (78, "_orders.PlaceOrder(SelectedOrder);"), (91, "_orders.PlaceOrder(order with { Express = true });")),
            Caller(Item("Reorder(Order previous)", 6, "Contoso.App.ViewModels.MainViewModel", "Contoso.App/ViewModels/MainViewModel.cs", 33),
                (40, "orders.PlaceOrder(previous.Copy());")),
            Caller(Item("PlaceOrder_adds_to_history()", 6, "Contoso.Tests.OrderServiceTests", "Contoso.Tests/OrderServiceTests.cs", 12),
                (17, "service.PlaceOrder(order);")));
        return hierarchy;
    });
}
