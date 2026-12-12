using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AvaloniaEdit.CodeCompletion;
using Avalonia.Controls;
using Avalonia.Media;
using AXamlIDE.Models;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Shell;

namespace AXamlIDE.Editor.SignatureHelp;

/// <summary>
/// Signature help popup (parameter hints). Re-requests as the caret moves while it is open.
/// </summary>
public sealed class SignatureHelpController
{
    private readonly EditorContext _ctx;

    private ParameterInfoWindow? _insightWindow;
    private int _signatureHelpSequence;
    private CancellationTokenSource? _signatureHelpCts;

    public SignatureHelpController(EditorContext ctx)
    {
        _ctx = ctx;

        ctx.Editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (_insightWindow?.IsOpen == true && _ctx.Active is { } doc)
                RequestAsync(doc, triggerCharacter: null, isRetrigger: true).Forget();
        };

        ctx.Detaching += _ => Close();
    }

    public bool IsVisible => _insightWindow?.IsOpen == true;   // IsOpen, not IsVisible: a popup control is "visible" while closed

    public async Task RequestAsync(OpenDocument doc, string? triggerCharacter, bool isRetrigger = false)
    {
        if (!ReferenceEquals(doc, _ctx.Active)
            || _ctx.Languages.ConnectionFor(doc) is not { Client: var client, Sync: var sync })
            return;

        sync.Flush();
        var requestId = ++_signatureHelpSequence;
        _signatureHelpCts?.Cancel();
        var cancellation = _signatureHelpCts = new CancellationTokenSource();
        var location = doc.Document.GetLocation(_ctx.Editor.CaretOffset);

        try
        {
            var help = await client.SignatureHelpAsync(
                doc.Uri,
                location.Line - 1,
                location.Column - 1,
                triggerCharacter,
                isRetrigger,
                cancellation.Token);

            if (cancellation.IsCancellationRequested
                || requestId != _signatureHelpSequence
                || !ReferenceEquals(doc, _ctx.Active))
                return;

            if (help is null)
            {
                Close();
                return;
            }

            var items = help.Signatures.Select(signature =>
            {
                var activeParameter = help.ActiveParameter ?? signature.ActiveParameter;
                var contentParts = new List<string>();
                if (signature.Documentation is { Length: > 0 } documentation)
                    contentParts.Add(documentation);

                if (activeParameter is not ({ } parameterIndex and >= 0)
                    || parameterIndex >= signature.Parameters.Count)
                    return new SignatureInsightItem(
                        signature.Label,
                        string.Join(Environment.NewLine + Environment.NewLine, contentParts));
                var parameter = signature.Parameters[parameterIndex];
                // As VS: "value: The value to write." (the header already shows which parameter, in bold).
                if (!string.IsNullOrWhiteSpace(parameter.Documentation))
                {
                    var name = parameter.Label.Trim();
                    name = name[(name.LastIndexOf(' ') + 1)..];
                    contentParts.Add($"{name}: {parameter.Documentation}");
                }

                return new SignatureInsightItem(
                    signature.Label,
                    string.Join(Environment.NewLine + Environment.NewLine, contentParts),
                    parameter.Label);
            }).ToArray();

            Show(items, help.ActiveSignature, colored: doc.LanguageId == LanguageIds.CSharp);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Signature help failed: {ex}");
            if (requestId == _signatureHelpSequence)
                Close();
        }
        finally
        {
            if (ReferenceEquals(_signatureHelpCts, cancellation))
                _signatureHelpCts = null;
            cancellation.Dispose();
        }
    }

    private void Show(IReadOnlyList<SignatureInsightItem> items, int activeSignature, bool colored)
    {
        if (items.Count == 0)
        {
            Close();
            return;
        }

        if (_insightWindow is null)
        {
            _insightWindow = new ParameterInfoWindow(_ctx.Editor.TextArea);
            _insightWindow.Closed += (_, _) => _insightWindow = null;
        }

        _insightWindow.Provider = new SignatureOverloadProvider(
            items,
            Math.Clamp(activeSignature, 0, items.Count - 1),
            colored ? Header : null);

        if (!_insightWindow.IsOpen)
            _insightWindow.Show();
        _insightWindow.FitAllOverloads();
    }

    /// <summary>The signature coloured as in the editor (VS's parameter info), with the current parameter in bold.</summary>
    private object Header(SignatureInsightItem item)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = _ctx.Editor.FontFamily };   // width: Styles/OverloadViewerTheme.axaml
        block.Inlines!.AddRange(_ctx.Highlighter.HighlightSignature(item.Header, ParameterRange(item.Header, item.ActiveParameter)));
        return block;
    }

    /// <summary>Where the parameter's label is in the signature: searched for after the opening bracket, so a
    /// parameter named like the method isn't found in its name.</summary>
    private static (int Start, int Length)? ParameterRange(string signature, string? parameter)
    {
        if (string.IsNullOrEmpty(parameter))
            return null;
        var open = signature.IndexOfAny(['(', '[']);
        var at = signature.IndexOf(parameter, Math.Max(open, 0), StringComparison.Ordinal);
        return at < 0 ? null : (at, parameter.Length);
    }

    public void Close()
    {
        _signatureHelpSequence++;
        _signatureHelpCts?.Cancel();
        _insightWindow?.Close();
        _insightWindow = null;
    }
}
