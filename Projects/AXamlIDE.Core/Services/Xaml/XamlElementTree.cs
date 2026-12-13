using System;
using System.Collections.Generic;
using AXamlIDE.CompletionEngine.Parsing;

namespace AXamlIDE.Services.Xaml;

/// <summary>An attribute with where its value is, for checks that point at the value.</summary>
/// <param name="ValueStart">Just after the opening quote; -1 when the value isn't finished.</param>
public sealed record XamlElementAttribute(string Name, string? Value, int NameStart, int ValueStart);

/// <summary>
/// One element of an AXAML file, with its parent and children. <see cref="End"/> is just past its end tag (or its
/// "/&gt;"); for an element that's never closed (mid-edit), the end of the text.
/// </summary>
public sealed class XamlElement
{
    public required string Name { get; init; }
    public required int Start { get; init; }
    /// <summary>Just past the start tag's '&gt;'.</summary>
    public required int StartTagEnd { get; init; }
    public int End { get; internal set; }
    public bool IsSelfClosing { get; init; }
    public required IReadOnlyList<XamlElementAttribute> Attributes { get; init; }
    public XamlElement? Parent { get; init; }
    public List<XamlElement> Children { get; } = [];

    /// <summary>The name without its xmlns prefix: "local:Foo" is "Foo", "Grid.Row" stays "Grid.Row".</summary>
    public string LocalName => Name[(Name.IndexOf(':') + 1)..];

    /// <summary>A property element (&lt;Button.Content&gt;) rather than an object.</summary>
    public bool IsPropertyElement => LocalName.Contains('.');

    public XamlElementAttribute? Attribute(string name)
    {
        foreach (var attribute in Attributes)
            if (attribute.Name == name)
                return attribute;
        return null;
    }

    /// <summary>The attribute whose name, without its prefix, is <paramref name="localName"/> (x:DataType, d:DataContext...).</summary>
    public XamlElementAttribute? AttributeByLocalName(string localName)
    {
        foreach (var attribute in Attributes)
            if (attribute.Name.AsSpan(attribute.Name.IndexOf(':') + 1).SequenceEqual(localName))
                return attribute;
        return null;
    }

    public IEnumerable<XamlElement> Ancestors()
    {
        for (var parent = Parent; parent is not null; parent = parent.Parent)
            yield return parent;
    }

    public IEnumerable<XamlElement> DescendantsAndSelf()
    {
        yield return this;
        foreach (var child in Children)
            foreach (var descendant in child.DescendantsAndSelf())
                yield return descendant;
    }
}

/// <summary>
/// Builds the element tree of an AXAML file by scanning characters, forgiving of half-typed markup: an end tag that
/// doesn't match closes back to the element it names (or is ignored), and what's left open runs to the end. Comments,
/// CDATA and processing instructions are skipped. Used by the IDE's own AXAML checks (<see cref="XamlLint"/>), which
/// need to know what an element is inside.
/// </summary>
public static class XamlElementTree
{
    /// <summary>The root elements (normally one) of the text.</summary>
    public static IReadOnlyList<XamlElement> Parse(string text)
    {
        var roots = new List<XamlElement>();
        var open = new List<XamlElement>();
        var i = 0;
        while ((i = text.IndexOf('<', i)) >= 0)
        {
            if (Skip(text, i, "<!--", "-->") is { } afterComment)
            {
                i = afterComment;
                continue;
            }
            if (Skip(text, i, "<![CDATA[", "]]>") is { } afterCData)
            {
                i = afterCData;
                continue;
            }
            if (Skip(text, i, "<?", "?>") is { } afterInstruction)
            {
                i = afterInstruction;
                continue;
            }

            if (i + 1 < text.Length && text[i + 1] == '/')
            {
                i = CloseElement(text, i, open);
                continue;
            }

            if (XamlTagScanner.ReadStartTag(text.AsSpan(), i) is not { } tag)
            {
                i++;
                continue;
            }

            var (tagEnd, selfClosing) = FindTagEnd(text, i);
            var parent = open.Count > 0 ? open[^1] : null;
            var element = new XamlElement
            {
                Name = tag.Name,
                Start = i,
                StartTagEnd = tagEnd,
                IsSelfClosing = selfClosing,
                Attributes = Attributes(text, tag),
                Parent = parent,
                End = selfClosing ? tagEnd : text.Length
            };
            if (parent is null)
                roots.Add(element);
            else
                parent.Children.Add(element);
            if (!selfClosing)
                open.Add(element);
            i = Math.Max(tagEnd, i + 1);
        }
        return roots;
    }

    /// <summary>Past the end of the construct starting at <paramref name="i"/>, or null when it isn't one.</summary>
    private static int? Skip(string text, int i, string opening, string closing)
    {
        if (string.CompareOrdinal(text, i, opening, 0, opening.Length) != 0)
            return null;
        var end = text.IndexOf(closing, i + opening.Length, StringComparison.Ordinal);
        return end < 0 ? text.Length : end + closing.Length;
    }

    /// <summary>"&lt;/Name&gt;" at <paramref name="i"/>: closes that element (and any left open inside it).</summary>
    private static int CloseElement(string text, int i, List<XamlElement> open)
    {
        var nameStart = i + 2;
        var nameEnd = nameStart;
        while (nameEnd < text.Length && XamlTagScanner.IsNameChar(text[nameEnd]))
            nameEnd++;
        var name = text[nameStart..nameEnd];
        var close = text.IndexOf('>', nameEnd);
        var end = close < 0 ? text.Length : close + 1;

        var index = open.FindLastIndex(element => element.Name == name);
        if (index < 0)
            return end;   // closes nothing that's open: a stray end tag
        for (var k = open.Count - 1; k >= index; k--)
            open[k].End = end;
        open.RemoveRange(index, open.Count - index);
        return end;
    }

    /// <summary>Just past the start tag's '&gt;' (quotes respected), and whether it ends "/&gt;".</summary>
    private static (int End, bool SelfClosing) FindTagEnd(string text, int start)
    {
        char? quote = null;
        for (var i = start + 1; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is { } q)
            {
                if (c == q)
                    quote = null;
                continue;
            }
            switch (c)
            {
                case '"' or '\'':
                    quote = c;
                    break;
                case '>':
                    return (i + 1, text[i - 1] == '/');
                case '<':
                    return (i, false);   // the next tag starts: this one was never finished
            }
        }
        return (text.Length, false);
    }

    private static List<XamlElementAttribute> Attributes(string text, XamlStartTag tag)
    {
        var attributes = new List<XamlElementAttribute>(tag.Attributes.Count);
        foreach (var attribute in tag.Attributes)
        {
            var valueStart = -1;
            if (attribute.Value is not null)
            {
                var quote = text.IndexOfAny(['"', '\''], attribute.NameStart + attribute.Name.Length);
                if (quote >= 0)
                    valueStart = quote + 1;
            }
            attributes.Add(new XamlElementAttribute(attribute.Name, attribute.Value, attribute.NameStart, valueStart));
        }
        return attributes;
    }
}
