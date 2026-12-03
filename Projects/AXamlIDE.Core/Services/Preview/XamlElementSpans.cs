using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;

namespace AXamlIDE.Services.Preview;

/// <summary>One element of a XAML document, as offsets into its text.</summary>
/// <param name="Start">The element's '&lt;'.</param>
/// <param name="NameStart">Its name, just after the '&lt;': where Avalonia's XamlSourceInfo points (line and column).</param>
/// <param name="StartTagEnd">Just after the start tag's '&gt;' (for &lt;X /&gt; that is also <paramref name="End"/>).</param>
/// <param name="End">Just after the element's last '&gt;'.</param>
/// <param name="Parent">The index of the enclosing element in the list, or -1 for the root.</param>
/// <param name="QualifiedName">The name as written, with its prefix ("local:Card").</param>
public sealed record XamlElementSpan(string Name, string NamespaceUri, int Start, int NameStart, int StartTagEnd, int End, int Parent, string QualifiedName)
{
    /// <summary>A property element (&lt;Grid.RowDefinitions&gt;), not an object.</summary>
    public bool IsPropertyElement => Name.Contains('.');
}

/// <summary>
/// The elements of a XAML document with where they are in its text, read with XmlReader (its line information gives
/// each name's place, a short scan gives the brackets). In document order, so a parent comes before its children.
/// </summary>
public static class XamlElementSpans
{
    /// <summary>The elements, or null when the text isn't well-formed XML (half typed): there's nothing to map then.</summary>
    public static IReadOnlyList<XamlElementSpan>? Read(string text)
    {
        var lines = new LineStarts(text);
        var elements = new List<XamlElementSpan>();
        var open = new Stack<int>();
        try
        {
            using var reader = XmlReader.Create(new StringReader(text),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var info = (IXmlLineInfo)reader;
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                    {
                        var nameStart = lines.Offset(info.LineNumber, info.LinePosition);
                        var start = nameStart - 1;
                        var tagEnd = EndOfTag(text, nameStart);
                        var parent = open.Count > 0 ? open.Peek() : -1;
                        elements.Add(new XamlElementSpan(reader.LocalName, reader.NamespaceURI, start, nameStart, tagEnd,
                            reader.IsEmptyElement ? tagEnd : -1, parent, reader.Name));
                        if (!reader.IsEmptyElement)
                            open.Push(elements.Count - 1);
                        break;
                    }
                    case XmlNodeType.EndElement:
                    {
                        var index = open.Pop();
                        var end = EndOfTag(text, lines.Offset(info.LineNumber, info.LinePosition));
                        elements[index] = elements[index] with { End = end };
                        break;
                    }
                }
            }
        }
        catch (XmlException)
        {
            return null;
        }
        return elements;
    }

    /// <summary>The innermost element whose text contains <paramref name="offset"/> (its brackets included), or -1.</summary>
    public static int Innermost(IReadOnlyList<XamlElementSpan> elements, int offset)
    {
        var found = -1;
        for (var i = 0; i < elements.Count; i++)
        {
            var element = elements[i];
            if (element.Start > offset)
                break;   // document order: nothing later starts before the offset
            if (offset < element.End)
                found = i;
        }
        return found;
    }

    /// <summary>Just after the '&gt;' that closes the tag starting at <paramref name="from"/>; quoted values may hold '&gt;'.</summary>
    private static int EndOfTag(string text, int from)
    {
        var quote = '\0';
        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
            }
            else if (c is '"' or '\'')
                quote = c;
            else if (c == '>')
                return i + 1;
        }
        return text.Length;
    }
}

/// <summary>Line and column (both from 1, as XmlReader and Avalonia's XamlSourceInfo count) to and from offsets.</summary>
public sealed class LineStarts
{
    private readonly List<int> _starts = [0];

    public LineStarts(string text)
    {
        for (var i = 0; i < text.Length; i++)
            if (text[i] == '\n')
                _starts.Add(i + 1);
    }

    public int Offset(int line, int column)
        => _starts[Math.Clamp(line - 1, 0, _starts.Count - 1)] + Math.Max(column - 1, 0);

    public (int Line, int Column) Position(int offset)
    {
        var line = _starts.BinarySearch(offset);
        if (line < 0)
            line = ~line - 1;
        return (line + 1, offset - _starts[line] + 1);
    }
}
