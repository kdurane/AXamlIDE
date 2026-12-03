using System;
using AvaloniaEdit.Rendering;

namespace AXamlIDE.Editor.GhostText;

/// <summary>
/// Puts the faded suggestion (<see cref="GhostTextControl"/>) into its line at one offset. It takes up room in the
/// line but isn't part of the text. Set <see cref="Offset"/> to -1 to show nothing; redraw the text view after a change.
/// </summary>
internal sealed class GhostTextGenerator(Func<string, GhostTextControl> createControl) : VisualLineElementGenerator
{
    public int Offset { get; set; } = -1;

    public string Text { get; set; } = "";

    public override int GetFirstInterestedOffset(int startOffset)
        => Offset >= startOffset ? Offset : -1;

    public override VisualLineElement? ConstructElement(int offset)
        => offset == Offset && Text.Length > 0 ? new InlineObjectElement(0, createControl(Text)) : null;
}
