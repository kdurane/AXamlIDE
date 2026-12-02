using System.Text.Json;
using AXamlIDE.Services.Debugging;

namespace AXamlIDE.Tests;

public sealed class DebugExceptionInfoTests
{
    private static DebugExceptionInfo Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return DebugExceptionInfo.Parse(document.RootElement);
    }

    [Fact]
    public void Reads_SharpDbg_details_with_inner_exceptions()
    {
        var info = Parse("""
            {
              "exceptionId": "System.InvalidOperationException",
              "description": "Loading failed",
              "breakMode": "userUnhandled",
              "details": {
                "message": "Loading failed",
                "typeName": "InvalidOperationException",
                "fullTypeName": "System.InvalidOperationException",
                "evaluateName": "$exception",
                "stackTrace": "   at App.Load() in /src/App.cs:line 12\n   at App.Main()",
                "innerException": [
                  { "message": "Could not find file 'a.json'.", "fullTypeName": "System.IO.FileNotFoundException" }
                ]
              }
            }
            """);

        Assert.Equal("Exception User-Unhandled", info.Title);
        Assert.True(info.IsUnhandled);
        Assert.Equal("System.InvalidOperationException", info.Exception.TypeName);
        Assert.Equal("$exception", info.EvaluateName);
        Assert.Equal("System.IO.FileNotFoundException", Assert.Single(info.Exception.Inner).TypeName);
        Assert.Equal("""
            System.InvalidOperationException: Loading failed
               at App.Load() in /src/App.cs:line 12
               at App.Main()
               ---> System.IO.FileNotFoundException: Could not find file 'a.json'.
            """.ReplaceLineEndings(), info.ToText().ReplaceLineEndings());
    }

    [Fact]
    public void Without_details_uses_the_id_and_description()
    {
        var info = Parse("""{ "exceptionId": "System.Exception", "description": "Boom", "breakMode": "always" }""");

        Assert.Equal("Exception Thrown", info.Title);
        Assert.False(info.IsUnhandled);
        Assert.Equal("System.Exception", info.Exception.TypeName);
        Assert.Equal("Boom", info.Exception.Message);
        Assert.Equal("$exception", info.EvaluateName);
        Assert.Equal("System.Exception: Boom", info.ToText());
    }

    [Fact]
    public void Unhandled_is_worded_as_Visual_Studio_does()
        => Assert.Equal("Exception Unhandled", Parse("""{ "exceptionId": "X", "breakMode": "unhandled" }""").Title);
}
