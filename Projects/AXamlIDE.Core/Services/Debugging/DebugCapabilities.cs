using System.Text.Json;

namespace AXamlIDE.Services.Debugging;

/// <summary>
/// What a debug adapter says it can do, from its reply to DAP's initialize. Only the parts the IDE asks about:
/// features that need them are hidden (or fall back) when the adapter can't.
/// SharpDbg 0.1.21: all but SetExpression. netcoredbg: SetExpression and SetVariable only.
/// </summary>
/// <param name="SetExpression">Assign to an expression (setExpression): the Watch window's edits.</param>
/// <param name="SetVariable">Assign to a variable by its row (setVariable): Locals and any expanded member.</param>
/// <param name="GotoTargets">Move the next statement (gotoTargets / goto): Set Next Statement.</param>
/// <param name="LogPoints">Breakpoints that print a message and go on (a source breakpoint's logMessage).</param>
public sealed record DebugCapabilities(bool SetExpression, bool SetVariable, bool GotoTargets, bool LogPoints)
{
    /// <summary>Before initialize has answered: nothing beyond what every adapter does.</summary>
    public static readonly DebugCapabilities None = new(false, false, false, false);

    /// <summary>From the initialize response's body (DAP's Capabilities); missing means false.</summary>
    public static DebugCapabilities From(JsonElement body)
    {
        bool Has(string name) => body.ValueKind == JsonValueKind.Object
                                 && body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        return new DebugCapabilities(
            Has("supportsSetExpression"),
            Has("supportsSetVariable"),
            Has("supportsGotoTargetsRequest"),
            Has("supportsLogPoints"));
    }
}
