using System;
using System.Text;
using System.Text.Json;
using AXamlIDE.RoslynExtension;
using AXamlIDE.Services.Running;

namespace AXamlIDE.Tests;

public sealed class CSharpHotReloadProtocolTests
{
    private static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    private static HotReloadUpdateResponse Blocked(string id, string message)
        => new("blocked", [], [new HotReloadProblem(id, message, "/src/MainViewModel.cs", 12, 5, true)]);

    [Fact]
    public void Applied_when_the_app_takes_it()
        => Assert.Equal("C# Hot Reload: applied.",
            CSharpHotReloadProtocol.Describe(new HotReloadUpdateResponse("ready", [], []), "ok 1"));

    [Fact]
    public void A_rude_edit_asks_for_a_restart()
        => Assert.Equal("C# Hot Reload: MainViewModel.cs(12): Deleting method 'Go' requires restarting. Restart the app to see this change.",
            CSharpHotReloadProtocol.Describe(Blocked("ENC0033", "Deleting method 'Go' requires restarting."), null));

    [Fact]
    public void A_compile_error_waits_for_the_code()
        => Assert.Equal("C# Hot Reload waits for the code to compile: MainViewModel.cs(12): The name 'x' does not exist.",
            CSharpHotReloadProtocol.Describe(Blocked("CS0103", "The name 'x' does not exist."), null));

    [Fact]
    public void The_apps_refusal_is_shown()
        => Assert.Equal("C# Hot Reload: the app couldn't take the change (bad delta).",
            CSharpHotReloadProtocol.Describe(new HotReloadUpdateResponse("ready", [], []), "error 0 0 " + B64("bad delta\nstack")));

    [Fact]
    public void Nothing_to_apply()
        => Assert.Equal("C# Hot Reload: no changes the app runs.",
            CSharpHotReloadProtocol.Describe(new HotReloadUpdateResponse("none", [], []), null));

    [Fact]
    public void The_request_carries_the_updates_as_json()
    {
        var update = new HotReloadModuleUpdate(Guid.NewGuid(), "bWQ=", "aWw=", "cGRi", [0x02000002]);
        var parts = CSharpHotReloadProtocol.Request([update]).Split(' ');
        Assert.Equal("csharp", parts[0]);
        var sent = JsonSerializer.Deserialize<HotReloadModuleUpdate[]>(Convert.FromBase64String(parts[1]))!;
        Assert.Equal(update.Module, sent[0].Module);
        Assert.Equal([0x02000002], sent[0].UpdatedTypes);
    }
}
