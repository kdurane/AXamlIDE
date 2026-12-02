using System.Collections.Generic;
using System.Linq;
using System.Text;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace AXamlIDE.Editor.Hover;

/// <param name="Severity">An LspDiagnosticSeverity value.</param>
public sealed record HoverDiagnostic(int Severity, string Message);

/// <summary>
/// What a hover card shows, the same way for every language: the diagnostics under the pointer, the symbol's
/// signature (code), and its documentation (text). C# hovers come from Roslyn as markdown (a code block with
/// the signature, then paragraphs); AXAML hovers from the XAML engine as "signature, then summary" lines.
/// Both are read into this shape so <see cref="HoverCard"/> draws them alike.
/// </summary>
/// <param name="SignatureLanguage">The signature's language (a code fence's), which colours it; null leaves it plain.</param>
/// <param name="Documentation">The text, in runs: inline `code` (Roslyn's &lt;c&gt;, &lt;paramref&gt;...) is coloured like the signature.</param>
public sealed record HoverContent(IReadOnlyList<HoverDiagnostic> Diagnostics, string? Signature, IReadOnlyList<DocRun>? Documentation, string? SignatureLanguage = null)
{
    /// <summary>The XAML engine's signatures read like C# ("Avalonia.Controls.Button.Content : System.Object").</summary>
    public const string CSharp = "csharp";

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    public bool IsEmpty => Diagnostics.Count == 0 && string.IsNullOrWhiteSpace(Signature) && Documentation is null;

    /// <summary>A language server's hover: code blocks are the signature (in the first fence's language), everything else the documentation.</summary>
    public static (string? Signature, IReadOnlyList<DocRun>? Documentation, string? Language) FromMarkdown(string markdown)
    {
        var document = Markdown.Parse(markdown, Pipeline);
        var code = new List<string>();
        var text = new DocRunBuilder();
        string? language = null;
        foreach (var block in document)
        {
            if (block is CodeBlock codeBlock)
            {
                code.Add(codeBlock.Lines.ToString().TrimEnd());
                if (codeBlock is FencedCodeBlock { Info: { Length: > 0 } info })
                    language ??= info;
            }
            else
            {
                text.Paragraph();
                AddBlock(text, block);
            }
        }
        return (NullIfEmpty(string.Join("\n", code)), text.Build(), language);
    }

    /// <summary>Plain hover text (the XAML engine's): the first line is the signature, the rest the documentation.</summary>
    public static (string? Signature, IReadOnlyList<DocRun>? Documentation) FromPlainText(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n', 2);
        var documentation = lines.Length > 1 ? NullIfEmpty(lines[1].Trim()) : null;
        return (NullIfEmpty(lines[0].Trim()), documentation is null ? null : [new DocRun(documentation, IsCode: false)]);
    }

    /// <summary>A paragraph, heading, quote or list as runs; list items start their own line with a bullet.</summary>
    private static void AddBlock(DocRunBuilder text, Block block)
    {
        switch (block)
        {
            case LeafBlock { Inline: { } inlines }:
                AddInlines(text, inlines);
                break;
            case ListBlock list:
                var first = true;
                foreach (var item in list)
                {
                    if (!first)
                        text.Text("\n");
                    first = false;
                    text.Text("• ");
                    if (item is ContainerBlock children)
                        foreach (var child in children)
                            AddBlock(text, child);
                }
                break;
            case ContainerBlock container:
                foreach (var child in container)
                {
                    text.Paragraph();
                    AddBlock(text, child);
                }
                break;
        }
    }

    private static void AddInlines(DocRunBuilder text, ContainerInline inlines)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case CodeInline code:
                    text.Code(code.Content);
                    break;
                case LiteralInline literal:
                    text.Text(literal.Content.ToString().Replace('\u00a0', ' '));   // Roslyn joins words with &nbsp;
                    break;
                case HtmlEntityInline entity:
                    text.Text(entity.Transcoded.ToString().Replace('\u00a0', ' '));
                    break;
                case LineBreakInline lineBreak:
                    text.Text(lineBreak.IsHard ? "\n" : " ");
                    break;
                case AutolinkInline link:
                    text.Text(link.Url);
                    break;
                case HtmlInline html:
                    text.Text(html.Tag);
                    break;
                case ContainerInline container:   // emphasis, links: their text
                    AddInlines(text, container);
                    break;
            }
        }
    }

    private static string? NullIfEmpty(string text) => string.IsNullOrWhiteSpace(text) ? null : text;
}

/// <summary>A piece of hover documentation: plain text, or inline code (coloured, in the code font).</summary>
public sealed record DocRun(string Text, bool IsCode);

/// <summary>Collects runs, joining neighbours of the same kind and putting one blank line between paragraphs.</summary>
internal sealed class DocRunBuilder
{
    private readonly List<DocRun> _runs = [];
    private readonly StringBuilder _pending = new();
    private bool _pendingIsCode;
    private bool _paragraph;

    /// <summary>What follows starts a new paragraph (if anything came before).</summary>
    public void Paragraph() => _paragraph = _runs.Count > 0 || _pending.Length > 0;

    public void Text(string text) => Add(text, isCode: false);

    public void Code(string code) => Add(code, isCode: true);

    private void Add(string text, bool isCode)
    {
        if (text.Length == 0)
            return;
        if (_paragraph)
        {
            _paragraph = false;
            Add("\n\n", isCode: false);
        }
        if (_pending.Length > 0 && _pendingIsCode != isCode)
            Flush();
        _pendingIsCode = isCode;
        _pending.Append(text);
    }

    private void Flush()
    {
        if (_pending.Length > 0)
            _runs.Add(new DocRun(_pending.ToString(), _pendingIsCode));
        _pending.Clear();
    }

    /// <summary>The runs, or null when there's no text.</summary>
    public IReadOnlyList<DocRun>? Build()
    {
        Flush();
        return _runs.Any(run => !string.IsNullOrWhiteSpace(run.Text)) ? _runs : null;
    }
}
