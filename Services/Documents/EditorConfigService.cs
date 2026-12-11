using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using AXamlIDE.Models;
using AXamlIDE.Services.Indentation;
using AXamlIDE.Services.Settings;

namespace AXamlIDE.Services.Documents;

/// <summary>
/// What a project's .editorconfig says about each open file, as VS, VS Code and Rider do: its indentation
/// (<see cref="OpenDocument.Indentation"/>, worked out when it opens, when the indent settings change and when an
/// .editorconfig is saved here), and on save trim_trailing_whitespace and insert_final_newline.
/// end_of_line and charset aren't applied: a file keeps the line endings and encoding it has.
/// </summary>
public sealed class EditorConfigService
{
    private readonly DocumentManager _documents;
    private readonly IEditorSettings _settings;
    private readonly EditorConfigReader _reader = new();
    private EditorFeatureSettings _features;

    public EditorConfigService(DocumentManager documents, IEditorSettings settings)
    {
        _documents = documents;
        _settings = settings;
        _features = settings.Features;
        documents.Opened += Refresh;
        documents.Saved += OnSaved;
        settings.PropertyChanged += OnSettingsChanged;
    }

    /// <summary>
    /// Before saving: strips spaces at line ends (trim_trailing_whitespace = true) and adds or removes the final line
    /// break (insert_final_newline), in one undo step. Nothing without an .editorconfig saying so.
    /// </summary>
    public void ApplySaveRules(OpenDocument document)
    {
        if (document.IsReadOnly)
            return;
        var properties = _reader.PropertiesFor(document.Path);
        var trim = properties.GetValueOrDefault("trim_trailing_whitespace") == "true";
        bool? finalNewline = properties.GetValueOrDefault("insert_final_newline") switch
        {
            "true" => true,
            "false" => false,
            _ => null
        };
        if (!trim && finalNewline is null)
            return;

        var text = document.Document;
        using (text.RunUpdate())
        {
            if (trim)
            {
                // From the end, so the offsets of the lines still to do don't move.
                for (var number = text.LineCount; number >= 1; number--)
                {
                    var line = text.GetLineByNumber(number);
                    var end = line.EndOffset;
                    var start = end;
                    while (start > line.Offset && text.GetCharAt(start - 1) is ' ' or '\t')
                        start--;
                    if (start < end)
                        text.Remove(start, end - start);
                }
            }

            var last = text.GetLineByNumber(text.LineCount);
            if (finalNewline == true && text.LineCount >= 1 && last.Length > 0)
                text.Insert(text.TextLength, NewLineOf(document));
            else if (finalNewline == false)
            {
                // Every line break at the very end goes, as VS Code does.
                while (text.LineCount > 1 && text.GetLineByNumber(text.LineCount).Length == 0)
                {
                    var previous = text.GetLineByNumber(text.LineCount - 1);
                    text.Remove(previous.EndOffset, previous.DelimiterLength);
                }
            }
        }
    }

    private void Refresh(OpenDocument document)
    {
        IReadOnlyDictionary<string, string> properties;
        try
        {
            properties = document.IsReadOnly ? new Dictionary<string, string>() : _reader.PropertiesFor(document.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            properties = new Dictionary<string, string>();
        }
        document.Indentation = IndentOptions.Resolve(
            properties, document.Document.Text, _features.DetectIndentation, _features.IndentWithTabs, Math.Clamp(_features.IndentSize, 1, 16));
    }

    private void RefreshAll()
    {
        foreach (var document in _documents.Documents)
            Refresh(document);
    }

    private void OnSaved(OpenDocument document)
    {
        if (string.Equals(Path.GetFileName(document.Path), EditorConfigFile.FileName, StringComparison.OrdinalIgnoreCase))
            RefreshAll();
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IEditorSettings.Features))
            return;
        var features = _settings.Features;
        var changed = features.IndentSize != _features.IndentSize
                      || features.IndentWithTabs != _features.IndentWithTabs
                      || features.DetectIndentation != _features.DetectIndentation;
        _features = features;
        if (changed)
            RefreshAll();
    }

    /// <summary>The file's own line break (its first line's), else this machine's.</summary>
    private static string NewLineOf(OpenDocument document)
    {
        var text = document.Document;
        var first = text.GetLineByNumber(1);
        return first.DelimiterLength switch
        {
            2 => "\r\n",
            1 => text.GetText(first.EndOffset, 1),
            _ => Environment.NewLine
        };
    }
}
