using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using AXamlIDE.Editor.Highlighting;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Views;

namespace AXamlIDE.Editor.Hover;

/// <summary>
/// The hover card's look, shared by C# and AXAML (and the diagnostics shown in it):
///
///   ● error / warning message           (in the diagnostic's colour)
///     Quick Fix...  Ctrl+.              (when the language server has quick fixes)
///   ─────────────
///   signature                           (the editor's font, coloured as in the editor)
///   documentation                       (normal text, inline code in the editor's font and colours)
///   Go to Definition                    (when there's a symbol)
///
/// Colours are the Hover*/Diagnostic*/LinkBrush resources (Styles/ThemeResources.axaml), so it follows the theme.
/// </summary>
public static class HoverCard
{
    private const double MaxWidth = 560;

    /// <param name="onQuickFix">Shows the quick fixes; null when there are none to offer.</param>
    /// <param name="highlighter">Colours the signature in the editor's theme (null: plain).</param>
    /// <param name="onGoToDefinition">Goes to the symbol's definition; null for no link.</param>
    public static Control Create(HoverContent content, FontFamily codeFont, double codeFontSize, Action? onQuickFix,
        CodeHighlighter? highlighter = null, Action? onGoToDefinition = null)
    {
        var panel = new StackPanel { Spacing = 6, MaxWidth = MaxWidth };

        foreach (var diagnostic in content.Diagnostics)
            panel.Children.Add(DiagnosticRow(diagnostic));

        if (onQuickFix is not null && content.Diagnostics.Count > 0)
            panel.Children.Add(Link("Quick Fix...", "Ctrl+.", new Thickness(13, 0, 0, 0), onQuickFix));

        var hasSymbol = content.Signature is not null || content.Documentation is not null;
        if (content.Diagnostics.Count > 0 && hasSymbol)
            panel.Children.Add(new Border { Height = 1, Background = Brush("HoverBorderBrush"), Margin = new Thickness(0, 2) });

        if (content.Signature is { } signature)
        {
            var block = new SelectableTextBlock { FontFamily = codeFont, FontSize = codeFontSize, TextWrapping = TextWrapping.Wrap };
            if (Colored(highlighter, content.SignatureLanguage, signature) is { } inlines)
                block.Inlines!.AddRange(inlines);
            else
                block.Text = signature;
            panel.Children.Add(block);
        }

        if (content.Documentation is { } documentation)
        {
            var block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.9 };
            foreach (var run in documentation)
            {
                if (!run.IsCode)
                {
                    block.Inlines!.Add(new Run(run.Text));
                    continue;
                }
                // Inline code as VS shows <c> and <paramref>: the editor's font, coloured as the signature is.
                var code = new Span { FontFamily = codeFont };
                if (Colored(highlighter, content.SignatureLanguage, run.Text) is { } inlines)
                    code.Inlines.AddRange(inlines);
                else
                    code.Inlines.Add(new Run(run.Text));
                block.Inlines!.Add(code);
            }
            panel.Children.Add(block);
        }

        // No shortcut beside it: F12 or Ctrl+B, depending on the keymap.
        if (onGoToDefinition is not null && content.Signature is not null)
            panel.Children.Add(Link("Go to Definition", null, new Thickness(0), onGoToDefinition));

        return new Border
        {
            Classes = { "editorCard" },   // the frame all the editor's cards share (Styles/EditorStyles.axaml)
            Padding = new Thickness(10, 8),
            Child = new ScrollViewer
            {
                MaxHeight = 400,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = panel
            },
            [TextElement.FontSizeProperty] = 12.0
        };
    }

    /// <summary>A C# signature as VS colours Quick Info; another language as its grammar colours it; null for plain.</summary>
    private static System.Collections.Generic.IReadOnlyList<Inline>? Colored(CodeHighlighter? highlighter, string? language, string signature)
    {
        if (highlighter is null || language is null)
            return null;
        return language.ToLowerInvariant() is "csharp" or "cs" or "c#"
            ? highlighter.HighlightSignature(signature)
            : highlighter.Highlight(language, signature);
    }

    private static Control DiagnosticRow(HoverDiagnostic diagnostic)
    {
        var brush = Brush(diagnostic.Severity switch
        {
            LspDiagnosticSeverity.Error => "DiagnosticErrorBrush",
            LspDiagnosticSeverity.Warning => "DiagnosticWarningBrush",
            _ => "DiagnosticInfoBrush"
        });
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
        row.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = brush, Margin = new Thickness(0, 5, 0, 0), VerticalAlignment = VerticalAlignment.Top });
        var message = new SelectableTextBlock { Text = diagnostic.Message, TextWrapping = TextWrapping.Wrap, Foreground = brush };
        Grid.SetColumn(message, 1);
        row.Children.Add(message);
        return row;
    }

    /// <param name="shortcut">Shown dimmed after the link; null for none.</param>
    private static Control Link(string text, string? shortcut, Thickness padding, Action onClick)
    {
        var link = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = padding,
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            Focusable = false,   // Enter must stay with the editor
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = text, Foreground = Brush("LinkBrush"), TextDecorations = TextDecorations.Underline },
                    new TextBlock { Text = shortcut, Opacity = 0.6, IsVisible = shortcut is not null }
                }
            }
        };
        link.Click += (_, _) => onClick();
        return link;
    }

    private static IBrush? Brush(string key) => ThemeBrushes.Get(key);

    /// <summary>The severity colour of the worst diagnostic (for squiggles and markers).</summary>
    public static IBrush? DiagnosticBrush(int severity) => Brush(severity switch
    {
        LspDiagnosticSeverity.Error => "DiagnosticErrorBrush",
        LspDiagnosticSeverity.Warning => "DiagnosticWarningBrush",
        _ => "DiagnosticInfoBrush"
    });
}
