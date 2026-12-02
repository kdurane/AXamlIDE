namespace AXamlIDE.Models;

/// <param name="ActiveParameter">The label of the parameter the caret is in (shown in bold in the header), if any.</param>
public sealed record SignatureInsightItem(string Header, string Content, string? ActiveParameter = null);
