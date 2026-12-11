using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Commands;
using AXamlIDE.Messages;
using AXamlIDE.Models;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Indentation;
using AXamlIDE.Services.Lsp;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>
/// The bar along the bottom of one editor (Views/DocumentStatusBarView), as Visual Studio's: on the left the file's
/// errors and warnings ("No issues found" when there are none), arrows to the previous and next one in the file, and
/// Format Document; on the right Ln/Col, indentation, line endings and the encoding. Each tab has its own, so editors
/// side by side, or in other windows, each show their own file's.
/// </summary>
public sealed partial class DocumentStatusViewModel : ObservableObject,
    IRecipient<EditorStateChangedMessage>, IRecipient<DiagnosticsChangedMessage>
{
    /// <summary>The editor's indent width: AvaloniaEdit's default, which the editor doesn't change.</summary>
    private const int IndentationSize = 4;

    private readonly OpenDocument _document;
    private readonly DocumentCommands _commands;
    private readonly DocumentManager _documents;
    private readonly IMessenger _messenger;
    private bool _usesTabs;

    public DocumentStatusViewModel(OpenDocument document, DocumentCommands commands, DocumentManager documents, IMessenger messenger)
    {
        _document = document;
        _commands = commands;
        _documents = documents;
        _messenger = messenger;
        document.PropertyChanged += OnDocumentPropertyChanged;
        messenger.RegisterAll(this);   // weak: goes with the tab

        DetectIndentation();
        UpdateProblems();
        UpdatePosition();
    }

    // ---------------------------------------------------------------- the file's problems

    [ObservableProperty] public partial int ErrorCount { get; private set; }
    [ObservableProperty] public partial int WarningCount { get; private set; }

    /// <summary>No errors or warnings: a tick and "No issues found" instead of the counts.</summary>
    [ObservableProperty] public partial bool IsClean { get; private set; } = true;

    [ObservableProperty] public partial string ProblemsTip { get; private set; } = "";

    /// <summary>The diagnostics were re-read (after edits settle): new counts, and the indentation looked at again.</summary>
    public void Receive(DiagnosticsChangedMessage message)
    {
        if (!ReferenceEquals(message.Document, _document))
            return;
        DetectIndentation();
        UpdateProblems();
    }

    private void UpdateProblems()
    {
        ErrorCount = _document.ErrorCount;
        WarningCount = _document.WarningCount;
        IsClean = ErrorCount + WarningCount == 0;
        ProblemsTip = IsClean
            ? "No errors or warnings in this file"
            : $"{Count(ErrorCount, "error")} and {Count(WarningCount, "warning")} in this file: the arrows go to them";
        PreviousProblemCommand.NotifyCanExecuteChanged();
        NextProblemCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The previous error or warning in this file, before the caret (from the end after the first).</summary>
    [RelayCommand(CanExecute = nameof(HasProblems))]
    private void PreviousProblem() => GoToProblem(forward: false);

    /// <summary>The next error or warning in this file, after the caret (from the top after the last).</summary>
    [RelayCommand(CanExecute = nameof(HasProblems))]
    private void NextProblem() => GoToProblem(forward: true);

    private bool HasProblems() => !IsClean;

    private void GoToProblem(bool forward)
    {
        var starts = _document.Diagnostics
            .Where(diagnostic => diagnostic.Severity is (int)LspDiagnosticSeverity.Error or (int)LspDiagnosticSeverity.Warning)
            .Select(diagnostic => diagnostic.StartOffset)
            .Distinct()
            .Order()
            .ToList();
        if (starts.Count == 0)
            return;

        var caret = _document.CaretOffset;
        var target = forward
            ? starts.FirstOrDefault(start => start > caret, starts[0])
            : starts.LastOrDefault(start => start < caret, starts[^1]);
        _document.Reveal(target);
    }

    // ---------------------------------------------------------------- Format Document

    [RelayCommand]
    private Task Format() => _commands.FormatDocumentCommand.ExecuteAsync(_document);

    // ---------------------------------------------------------------- where the caret is, and how the file is written

    [ObservableProperty] public partial string CaretText { get; private set; } = "";
    [ObservableProperty] public partial string IndentText { get; private set; } = "";
    [ObservableProperty] public partial string LineEndingText { get; private set; } = "";
    [ObservableProperty] public partial string EncodingText { get; private set; } = "";

    /// <summary>The caret moved, or the text changed, in some editor; cheap enough to just look again.</summary>
    public void Receive(EditorStateChangedMessage message) => UpdatePosition();

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OpenDocument.Encoding))
            UpdatePosition();
    }

    /// <summary>Ln/Col clicked: Go To Line (Ctrl+G), as Visual Studio's. Only the front tab's editor takes editor actions,
    /// so this tab comes to the front first (it may be in a split or another window).</summary>
    [RelayCommand]
    private void GoToLine()
    {
        _documents.BringToFront(_document);
        _messenger.Send(new EditorActionMessage(EditorAction.GoToLine));
    }

    [RelayCommand]
    private Task ChangeEncoding() => _commands.ChangeEncodingCommand.ExecuteAsync(_document);

    private void UpdatePosition()
    {
        var text = _document.Document;
        var caret = text.GetLocation(Math.Min(_document.CaretOffset, text.TextLength));
        CaretText = $"Ln {caret.Line}, Col {caret.Column}";
        IndentText = _usesTabs ? "Tabs" : $"{IndentationSize} spaces";
        LineEndingText = LineEnding();
        EncodingText = FileEncodings.Name(_document.Encoding);
    }

    /// <summary>Tabs or spaces, the same way the editor picks them. It reads the whole text, so not on every caret move.</summary>
    private void DetectIndentation()
    {
        _usesTabs = IndentDetection.UsesTabs(_document.Document.Text);
        IndentText = _usesTabs ? "Tabs" : $"{IndentationSize} spaces";
    }

    /// <summary>The first line's ending: "LF" (Linux, macOS), "CRLF" (Windows) or "CR". A one-line file has none yet,
    /// so it gets this machine's.</summary>
    private string LineEnding()
    {
        var text = _document.Document;
        var first = text.GetLineByNumber(1);
        return first.DelimiterLength switch
        {
            2 => "CRLF",
            1 => text.GetCharAt(first.EndOffset) == '\r' ? "CR" : "LF",
            _ => Environment.NewLine == "\r\n" ? "CRLF" : "LF"
        };
    }

    private static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";
}
