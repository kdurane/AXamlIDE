using System;
using AXamlIDE.ViewModels;

namespace AXamlIDE.SampleData;

/// <summary>The Live Visual Tree showing the Contoso sample app's main window, with a button selected.</summary>
public static partial class DesignData
{
    public static LiveTreeViewModel LiveTree => LazyLiveTree.Value;

    private static readonly Lazy<LiveTreeViewModel> LazyLiveTree = new(() =>
    {
        var liveTree = Get<LiveTreeViewModel>();
        const string tree = """
            {"files":["avares://Contoso.App/Views/MainWindow.axaml","avares://Contoso.App/Views/OrdersView.axaml"],
             "roots":[{"i":1,"t":"MainWindow","k":[
               {"i":2,"t":"DockPanel","f":0,"l":14,"o":5,"k":[
                 {"i":3,"t":"Menu","n":"MainMenu","f":0,"l":15,"o":9},
                 {"i":4,"t":"OrdersView","f":0,"l":22,"o":9,"k":[
                   {"i":5,"t":"Grid","f":1,"l":10,"o":5,"k":[
                     {"i":6,"t":"TextBlock","c":"heading","f":1,"l":11,"o":9},
                     {"i":7,"t":"ListBox","n":"Orders","f":1,"l":12,"o":9},
                     {"i":8,"t":"StackPanel","f":1,"l":20,"o":9,"k":[
                       {"i":9,"t":"Button","n":"PlaceOrder","c":"accent","f":1,"l":21,"o":13},
                       {"i":10,"t":"Button","c":"icon","f":1,"l":24,"o":13},
                       {"i":11,"t":"ProgressBar","f":1,"l":27,"o":13,"h":true}]}]}]}]}]}]}
            """;
        liveTree.ShowForDesign(tree, 9,
        [
            new LiveProperty("Background", "#FF3794FF", "Style", null),
            new LiveProperty("Command", "AsyncRelayCommand", "LocalValue", null),
            new LiveProperty("Content", "Place order", "LocalValue", null),
            new LiveProperty("Column", "1", "LocalValue", "Grid"),
            new LiveProperty("IsEnabled", "True", "Style", null),
            new LiveProperty("Margin", "0,0,8,0", "Template", null),
            new LiveProperty("Padding", "12,6", "Style", null),
        ], "Avalonia.Controls.Button   ·   DataContext: Contoso.App.ViewModels.OrdersViewModel");
        return liveTree;
    });
}
