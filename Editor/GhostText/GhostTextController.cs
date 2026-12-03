using System;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AXamlIDE.Editor.GhostText;

/// <summary>
/// An inline suggestion, as Rider and Visual Studio show them: faded text at the caret that isn't in the document.
/// Tab takes it; anything else (typing, Enter, moving the caret, Escape) just carries on and it goes away.
/// One at a time; <see cref="TypingController"/> offers them (<c>{ get; set; }</c> after a property's name).
/// </summary>
public sealed class GhostTextController
{
    private readonly EditorContext _ctx;
    private readonly GhostTextGenerator _generator;
    private Action? _accept;

    public GhostTextController(EditorContext ctx)
    {
        _ctx = ctx;
        var textView = ctx.Editor.TextArea.TextView;
        _generator = new GhostTextGenerator(text => new GhostTextControl(text, textView, ctx.Editor.FontFamily, ctx.Editor.FontSize));
        textView.ElementGenerators.Add(_generator);

        // Tunnel: before the editor turns Tab into an indent (and before snippets' Tab, which isn't wanted here).
        ctx.Editor.TextArea.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        ctx.Editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (ctx.Editor.CaretOffset != _generator.Offset)
                Dismiss();
        };
        ctx.Editor.TextArea.DocumentChanged += (_, _) => Dismiss();
        ctx.Detaching += _ => Dismiss();
        ctx.TextChanged += _ => Dismiss();
    }

    public bool IsShowing => _generator.Offset >= 0;

    /// <summary>Show <paramref name="text"/> faded at the caret; Tab runs <paramref name="accept"/>.</summary>
    public void Show(string text, Action accept)
    {
        _generator.Offset = _ctx.Editor.CaretOffset;
        _generator.Text = text;
        _accept = accept;
        _ctx.Editor.TextArea.TextView.Redraw();
    }

    public void Dismiss()
    {
        if (!IsShowing)
            return;
        _generator.Offset = -1;
        _accept = null;
        _ctx.Editor.TextArea.TextView.Redraw();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsShowing)
            return;
        if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None && _ctx.Editor.CaretOffset == _generator.Offset
            && _accept is { } accept)
        {
            Dismiss();
            accept();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Dismiss();   // not handled: Escape still closes whatever else is open
        }
    }
}
