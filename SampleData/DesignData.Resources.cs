using System;
using AXamlIDE.Services.Languages;
using AXamlIDE.Services.Xaml;
using AXamlIDE.ViewModels;

namespace AXamlIDE.SampleData;

/// <summary>The Resources panel showing the Contoso sample's theme and a view's own resources.</summary>
public static partial class DesignData
{
    public static ResourcesViewModel Resources => LazyResources.Value;

    private static readonly Lazy<ResourcesViewModel> LazyResources = new(() =>
    {
        var resources = Get<ResourcesViewModel>();
        const string theme = """
            <ResourceDictionary xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <ResourceDictionary.ThemeDictionaries>
                    <ResourceDictionary x:Key="Dark">
                        <Color x:Key="AccentColor">#FF3794FF</Color>
                        <SolidColorBrush x:Key="PanelBrush" Color="#252526" />
                        <SolidColorBrush x:Key="CardBrush" Color="#2D2D30" />
                    </ResourceDictionary>
                    <ResourceDictionary x:Key="Light">
                        <Color x:Key="AccentColor">#FF005FB8</Color>
                        <SolidColorBrush x:Key="PanelBrush" Color="#F3F3F3" />
                        <SolidColorBrush x:Key="CardBrush" Color="#FFFFFF" />
                    </ResourceDictionary>
                </ResourceDictionary.ThemeDictionaries>
                <SolidColorBrush x:Key="AccentBrush" Color="{StaticResource AccentColor}" />
                <x:Double x:Key="RowHeight">22</x:Double>
                <Thickness x:Key="CardPadding">12,8</Thickness>
                <ControlTheme x:Key="FlatButton" TargetType="Button" />
                <StreamGeometry x:Key="Icon.Save">M17 3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2V7l-4-4zm-5 16a3 3 0 1 1 0-6 3 3 0 0 1 0 6zm3-10H5V5h10v4z</StreamGeometry>
                <StreamGeometry x:Key="Icon.Search">M15.5 14h-.79l-.28-.27A6.47 6.47 0 0 0 16 9.5 6.5 6.5 0 1 0 9.5 16c1.61 0 3.09-.59 4.23-1.57l.27.28v.79l5 4.99L20.49 19l-4.99-5zm-6 0C7.01 14 5 11.99 5 9.5S7.01 5 9.5 5 14 7.01 14 9.5 11.99 14 9.5 14z</StreamGeometry>
            </ResourceDictionary>
            """;
        const string view = """
            <UserControl xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <UserControl.Resources>
                    <SolidColorBrush x:Key="OrderTotalBrush" Color="SeaGreen" />
                </UserControl.Resources>
                <Border Background="{DynamicResource CardBrush}" Padding="{StaticResource CardPadding}" />
            </UserControl>
            """;
        var themePath = SamplePath("Contoso.App/Styles/Theme.axaml");
        var viewPath = SamplePath("Contoso.App/Views/OrdersView.axaml");
        var all = XamlResourceIndex.ResolveColors([.. XamlResourceIndex.Read(themePath, theme), .. XamlResourceIndex.Read(viewPath, view)]);
        var uses = XamlResourceIndex.CountUses([.. System.Linq.Enumerable.Select(all, r => r.Key)], [theme, view]);
        resources.ShowForDesign(new XamlResourceSnapshot(SamplePath("Contoso.App/Contoso.App.csproj"), all, uses), viewPath);
        return resources;
    });
}
