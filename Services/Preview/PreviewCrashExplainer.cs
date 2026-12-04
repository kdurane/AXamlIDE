using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Services.Documents;
using AXamlIDE.Services.Running;
using AXamlIDE.Services.Workspace;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.Services.Preview;

/// <summary>
/// Says why a preview host crashed, where the crash itself doesn't: a host that dies while starting the app
/// ("No precompiled XAML found for App") is nearly always running a project whose XAML didn't compile. In order:
/// AXAML that names a type the workspace no longer declares (a rename or delete left it behind; the build
/// doesn't always say so), else the last build's first error (XAML first), else a nudge to build. The answer
/// points at the file and line to fix, which Problems opens on double-click.
/// </summary>
public sealed class PreviewCrashExplainer
{
    private readonly IDocumentHost _documents;
    private IReadOnlyList<BuildDiagnostic> _lastBuildErrors = [];

    public PreviewCrashExplainer(IDocumentHost documents, IMessenger messenger)
    {
        _documents = documents;
        messenger.Register<PreviewCrashExplainer, BuildProblemsMessage>(this,
            (explainer, message) => explainer._lastBuildErrors = [.. message.Diagnostics.Where(d => d.IsError)]);
    }

    /// <summary><paramref name="crash"/> with its likely cause first (and that file's line), on the UI thread.</summary>
    public async Task<PreviewError> ExplainAsync(PreviewError crash)
    {
        if (await MissingTypesAsync() is { Count: > 0 } missing)
        {
            var first = missing[0];
            var more = missing.Count > 1 ? $" ({missing.Count - 1} more like it)" : "";
            return crash with
            {
                Message = $"The preview crashed: {Path.GetFileName(first.Path)} line {first.Line} uses {first.Prefix}:{first.Name}, " +
                          $"but there's no type {first.Name} in {first.Namespace} (renamed or deleted?){more}. " +
                          $"Fix it and build.{Environment.NewLine}{crash.Message}",
                Path = first.Path, Line = first.Line, Column = first.Column
            };
        }

        if (_lastBuildErrors.OrderByDescending(e => e.Path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase)).FirstOrDefault() is { } error)
            return crash with
            {
                Message = $"The preview crashed because the last build failed: {error.Message}{Environment.NewLine}{crash.Message}",
                Path = error.HasLocation ? error.Path : null,
                Line = error.HasLocation ? error.Line : null,
                Column = error.HasLocation ? error.Column : null
            };

        return crash.Message.Contains(PreviewHostCrash.MissingCompiledXamlHint, StringComparison.Ordinal)
            ? crash   // it already says to rebuild: a build may well "succeed" without compiling the XAML
            : crash with { Message = $"{crash.Message}{Environment.NewLine}Build the project: its errors usually say why." };
    }

    /// <summary>The workspace's AXAML that names undeclared types (open files as edited).</summary>
    private async Task<IReadOnlyList<XamlMissingTypes.Use>> MissingTypesAsync()
    {
        try
        {
            var files = (await _documents.GetWorkspaceFilesAsync())
                .Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
                .Select(path => (Path: path, Open: _documents.Find(path)?.Document.Text))   // documents are read on the UI thread
                .ToList();
            return await Task.Run(() =>
            {
                var texts = files.Select(file => (file.Path, Text: file.Open ?? Read(file.Path))).Where(file => file.Text is not null).ToList();
                return XamlMissingTypes.Find(
                    texts.Where(f => f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Select(f => (f.Path, f.Text!)),
                    texts.Where(f => f.Path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase)).Select(f => (f.Path, f.Text!)));
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [];
        }

        static string? Read(string path)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
