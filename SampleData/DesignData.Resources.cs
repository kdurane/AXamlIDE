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
