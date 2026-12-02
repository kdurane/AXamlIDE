using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace AXamlIDE.Services.Debugging;

/// <summary>One exception as the debugger describes it (DAP's ExceptionDetails), with the ones inside it.</summary>
/// <param name="TypeName">The full type name when the debugger gives it (System.InvalidOperationException).</param>
/// <param name="EvaluateName">What to evaluate to see the exception object ($exception), when the debugger says.</param>
public sealed record DebugExceptionDetails(
    string TypeName,
    string Message,
    string? EvaluateName,
    string? StackTrace,
    IReadOnlyList<DebugExceptionDetails> Inner);

/// <summary>
/// Why the debugger stopped on an exception (DAP's exceptionInfo response), for Visual Studio's Exception Helper
/// at the throwing line, the Output pane and the MCP debug state.
/// </summary>
/// <param name="BreakMode">DAP's: "always" (thrown, and breaking on every throw), "unhandled", "userUnhandled".</param>
public sealed record DebugExceptionInfo(string BreakMode, DebugExceptionDetails Exception)
{
    /// <summary>The helper's title, as Visual Studio words it.</summary>
    public string Title => BreakMode switch
    {
        "unhandled" => "Exception Unhandled",
        "userUnhandled" => "Exception User-Unhandled",
        _ => "Exception Thrown"
    };

    /// <summary>Nothing will catch it (the program ends if you go on), as opposed to thrown and maybe caught.</summary>
    public bool IsUnhandled => BreakMode is "unhandled" or "userUnhandled";

    /// <summary>Visual Studio's View Details: the exception object to look at in the Watch window.</summary>
    public string EvaluateName => Exception.EvaluateName ?? "$exception";

    /// <summary>Visual Studio's Copy Details: type, message and stack, then each inner exception the same way.</summary>
    public string ToText()
    {
        var text = new StringBuilder();
        Append(Exception, 0);
        return text.ToString().TrimEnd();

        void Append(DebugExceptionDetails details, int depth)
        {
            var indent = new string(' ', depth * 3);
            text.Append(indent).Append(depth == 0 ? "" : "---> ").Append(details.TypeName);
            if (details.Message.Length > 0)
                text.Append(": ").Append(details.Message);
            text.AppendLine();
            if (details.StackTrace is { Length: > 0 } stack)
                foreach (var line in stack.ReplaceLineEndings("\n").Split('\n').Where(line => line.Trim().Length > 0))
                    text.Append(indent).AppendLine(line.TrimEnd());
            foreach (var inner in details.Inner)
                Append(inner, depth + 1);
        }
    }

    /// <summary>
    /// Read an exceptionInfo response body. SharpDbg and netcoredbg fill in details (type, message, stack, inner
    /// exceptions); a debugger that doesn't still gives exceptionId and description.
    /// </summary>
    public static DebugExceptionInfo Parse(JsonElement body)
    {
        var id = String(body, "exceptionId") ?? "Exception";
        var description = String(body, "description") ?? "";
        var breakMode = String(body, "breakMode") ?? "always";
        var details = body.TryGetProperty("details", out var element) && element.ValueKind == JsonValueKind.Object
            ? ParseDetails(element, id, description)
            : new DebugExceptionDetails(id, description, null, null, []);
        return new DebugExceptionInfo(breakMode, details);
    }

    private static DebugExceptionDetails ParseDetails(JsonElement details, string fallbackType, string fallbackMessage)
    {
        var inner = details.TryGetProperty("innerException", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).Select(item => ParseDetails(item, "Exception", "")).ToList()
            : [];
        return new DebugExceptionDetails(
            String(details, "fullTypeName") ?? String(details, "typeName") ?? fallbackType,
            String(details, "message") ?? fallbackMessage,
            String(details, "evaluateName"),
            String(details, "stackTrace"),
            inner);
    }

    private static string? String(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;
}
