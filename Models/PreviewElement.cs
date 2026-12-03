using Avalonia;

namespace AXamlIDE.Models;

public enum PreviewElementKind
{
    /// <summary>A control made by an element of the document, at <see cref="PreviewElement.Line"/> and <see cref="PreviewElement.Column"/>.</summary>
    Element,
    /// <summary>The document's root element.</summary>
    Root,
    /// <summary>The preview knows no XAML positions: an Avalonia before 12.2, or a Release build of the app.</summary>
    NoSource
}

/// <summary>A control in the preview that click-to-code found: where its element is (line and column of the XAML the
/// preview was sent, from 1) and where it is drawn, in the previewed page's coordinates.</summary>
public sealed record PreviewElement(PreviewElementKind Kind, int Line, int Column, Rect Bounds);
