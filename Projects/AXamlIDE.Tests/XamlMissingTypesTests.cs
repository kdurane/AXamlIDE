using System.Linq;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Tests;

public sealed class XamlMissingTypesTests
{
    private const string Views = """
        namespace Nidea.Views;

        public partial class ItemBrandSettingsView : UserControl { }
        public class TagsExtension { }
        """;

    [Fact]
    public void A_view_named_after_a_rename_is_found_with_its_line()
    {
        const string axaml = """
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:local="using:Nidea.Views"
                         xmlns:controls="using:SomeLibrary.Controls">
              <local:SettingsItemBrandView/>
              <local:ItemBrandSettingsView Tag="{local:Tags}"/>
              <controls:Fancy/>
            </UserControl>
            """;

        var missing = XamlMissingTypes.Find([("Views/ItemBrandSettingsView.axaml.cs", Views)], [("Setup.axaml", axaml)]);

        var use = Assert.Single(missing);
        Assert.Equal(new XamlMissingTypes.Use("Setup.axaml", 4, 4, "local", "SettingsItemBrandView", "Nidea.Views"), use);
    }

    [Fact]
    public void Selectors_attached_properties_and_data_types_count()
    {
        const string axaml = """
            <UserControl xmlns:local="using:Nidea.Views" x:DataType="local:Gone">
              <Style Selector="local|Gone2"/>
              <Border local:Gone3.Tip="x"/>
            </UserControl>
            """;

        var missing = XamlMissingTypes.Find([("a.cs", Views)], [("a.axaml", axaml)]);

        Assert.Equal(["Gone", "Gone2", "Gone3"], missing.Select(use => use.Name));
    }
}
