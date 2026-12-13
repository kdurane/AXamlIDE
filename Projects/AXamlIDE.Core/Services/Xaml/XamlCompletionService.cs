using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using AXamlIDE.CompletionEngine;
using AXamlIDE.CompletionEngine.AssemblyMetadata;
using AXamlIDE.CompletionEngine.Completion;
using AXamlIDE.CompletionEngine.Parsing;
using AXamlIDE.Services.Lsp;
using AXamlIDE.Services.Workspace;

namespace AXamlIDE.Services.Xaml;

public sealed class XamlCompletionService
{
    private sealed record MetadataEntry(string AssemblyPath, DateTime AssemblyLastWriteUtc, string? AssetsPath, DateTime AssetsLastWriteUtc, Task<MetadataBundle> Metadata);
    private sealed record MetadataBundle(Metadata Metadata, IReadOnlyDictionary<string, string> Documentation, IReadOnlyList<string> AssemblyPaths, IReadOnlyDictionary<string, string> DocumentationFiles);
    public sealed record NavigationTarget(string AssemblyPath, string TypeFullName, string? DocumentationPath);

    /// <summary>
    /// The view-model property a binding path segment names (the caret on "StartupProjects" in
    /// {Binding Run.StartupProjects} gives RunViewModel.StartupProjects).
    /// </summary>
    /// <param name="Owner">Short name of the type the property is on ("RunViewModel").</param>
    /// <param name="OwnerFullName">Its full name, for matching symbols and documentation.</param>
    /// <param name="PropertyType">The property's type, for display ("ObservableCollection&lt;StartupProjectItem&gt;").</param>
    /// <param name="Compiled">Where the type is compiled, for showing decompiled source when it isn't in the workspace.</param>
    /// <param name="DeclaringFullName">The type that declares the property: Owner's, or a base class's (IsBusy on a
    /// ViewModelBase). Two bindings name the same property when this and Property match.</param>
    public sealed record BindingTarget(
        string Owner, string OwnerFullName, string Property, string? PropertyType, NavigationTarget? Compiled, string DeclaringFullName);
    /// <summary>What hovering in AXAML shows, from one lookup.</summary>
    /// <param name="Binding">On a binding path: the bound property, so the caller can ask the C# server for its richer
    /// hover first. Null elsewhere.</param>
    /// <param name="Text">The engine's own hover: a signature line, then the summary.</param>
    public sealed record XamlHover(BindingTarget? Binding, string Text);

    /// <param name="CheckedAt">Environment.TickCount64 when the files were last listed.</param>
    private sealed record ProjectXamlEntry(int FileCount, DateTime NewestWriteUtc, XamlProjectInfo Info, long CheckedAt);

    /// <summary>
    /// How long a scan of the project's .axaml files is trusted without listing them again. Saves and file changes
    /// the IDE hears about (<see cref="ForgetProjectXaml"/>) count at once; this only bounds how stale a change made
    /// outside the IDE (with nothing watching) can be. Listing them on every completion was a folder walk per key.
    /// </summary>
    private static readonly TimeSpan ProjectXamlRecheck = TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<string, MetadataEntry> _metadata = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ProjectXamlEntry> _projectXaml = new(StringComparer.OrdinalIgnoreCase);

    // Project path -> the built DLL its metadata is read from. Finding it walks bin/, so it's looked for once and then
    // only checked to still exist; a build can put a newer one elsewhere, so ForgetBuiltAssemblies runs after builds.
    private readonly ConcurrentDictionary<string, string> _builtAssemblies = new(StringComparer.OrdinalIgnoreCase);
    private readonly MetadataReader _reader = new(new DnlibMetadataProvider());
    private readonly CompletionEngine.Completion.CompletionEngine _engine = new();
    private readonly object _engineGate = new();

    public async Task<CompletionSet?> GetCompletionsAsync(string projectPath, string assemblyName, string text, int caretOffset, string? outputPath = null, string? assetsPath = null)
    {
        var (targetAssembly, bundle) = await GetMetadataAsync(projectPath, assemblyName, outputPath, assetsPath);
        var projectXaml = GetProjectXaml(projectPath);
        lock (_engineGate)
        {
            AddSourceProperties(bundle.Metadata);
            return _engine.GetCompletions(
                bundle.Metadata, text, caretOffset, Path.GetFileNameWithoutExtension(targetAssembly), projectXaml);
        }
    }

    // Type full name -> the property names its C# source has now (see SetSourceProperties).
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _sourceProperties = new(StringComparer.Ordinal);

    /// <summary>
    /// The properties a project type has in its source right now, from the C# language server. Metadata is read from
    /// the built DLL, so without these a property added since the last build isn't offered in {Binding ...}: an
    /// [ObservableProperty], a [RelayCommand]'s SaveCommand (both made by a source generator), or a plain new one.
    /// Rider offers them straight away. Ones the DLL already has are left as they are.
    /// </summary>
    public void SetSourceProperties(string typeFullName, IReadOnlyList<string> propertyNames)
        => _sourceProperties[typeFullName] = propertyNames;

    /// <summary>Give the built types the properties their source has gained (called under the engine lock).</summary>
    private void AddSourceProperties(Metadata metadata)
    {
        foreach (var (fullName, names) in _sourceProperties)
        {
            if (!metadata.InverseNamespace.TryGetValue(fullName, out var ns)
                || !metadata.Namespaces.TryGetValue(ns, out var types)
                || !types.TryGetValue(fullName[(fullName.LastIndexOf('.') + 1)..], out var type))
                continue;   // not built yet at all: nothing to add to
            foreach (var name in names)
                if (!type.Properties.Exists(p => p.Name == name))
                    type.Properties.Add(new MetadataProperty(name, Type: null, DeclaringType: type, IsAttached: false,
                        IsStatic: false, HasGetter: true, HasSetter: false));
        }
    }

    /// <summary>A build finished: look for each project's DLL again (it may now be in another output folder).</summary>
    public void ForgetBuiltAssemblies() => _builtAssemblies.Clear();

    /// <summary>
    /// An .axaml file was saved, added or removed: the next completion in its project lists the files again rather
    /// than trusting the last scan for up to <see cref="ProjectXamlRecheck"/>.
    /// </summary>
    public void ForgetProjectXaml(string changedPath)
    {
        var path = Path.GetFullPath(changedPath);
        foreach (var directory in _projectXaml.Keys)
            if (path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                _projectXaml.TryRemove(directory, out _);
    }

    /// <summary>
    /// The x:Keys and selector style classes in the project's .axaml files, for {StaticResource ...} and Classes="...".
    /// Read again when a file is added, removed or saved (the open document's unsaved text is read by the engine itself).
    /// </summary>
    private XamlProjectInfo GetProjectXaml(string projectPath)
    {
        var projectDirectory = Path.GetDirectoryName(Path.GetFullPath(projectPath));
        if (projectDirectory is null || !Directory.Exists(projectDirectory))
            return XamlProjectInfo.Empty;

        var now = Environment.TickCount64;
        if (_projectXaml.TryGetValue(projectDirectory, out var recent)
            && now - recent.CheckedAt < (long)ProjectXamlRecheck.TotalMilliseconds)
            return recent.Info;

        var files = Directory.EnumerateFiles(projectDirectory, "*.axaml",
                new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Where(path => !IsBuildOutput(Path.GetRelativePath(projectDirectory, path)))
            .Select(path => new FileInfo(path))
            .ToList();
        var newest = files.Count == 0 ? DateTime.MinValue : files.Max(file => file.LastWriteTimeUtc);

        // Listing them is cheap next to reading them all: only read again when a file was added, removed or written.
        if (_projectXaml.TryGetValue(projectDirectory, out var cached)
            && cached.FileCount == files.Count && cached.NewestWriteUtc == newest)
        {
            _projectXaml[projectDirectory] = cached with { CheckedAt = now };
            return cached.Info;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        var classes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            try
            {
                var xaml = File.ReadAllText(file.FullName);
                keys.UnionWith(XamlTagScanner.ResourceKeys(xaml));
                classes.UnionWith(XamlTagScanner.StyleClasses(xaml));
            }
            catch (IOException)
            {
                // Being written: picked up on the next request
            }
        }

        var info = new XamlProjectInfo(keys, classes);
        _projectXaml[projectDirectory] = new ProjectXamlEntry(files.Count, newest, info, now);
        return info;

        static bool IsBuildOutput(string relativePath)
        {
            var firstSegment = relativePath.Split(Path.DirectorySeparatorChar)[0];
            return firstSegment is "bin" or "obj" || firstSegment.StartsWith('.');
        }
    }

    /// <summary>
    /// The hover at the offset, or null for nothing to show. On a binding path it carries the bound property too,
    /// found in the same pass, so the caller needn't look the binding up again to try the C# server's hover.
    /// </summary>
    public async Task<XamlHover?> GetHoverAsync(string projectPath, string assemblyName, string text, int offset, string? outputPath = null, string? assetsPath = null)
    {
        var (targetAssembly, bundle) = await GetMetadataAsync(projectPath, assemblyName, outputPath, assetsPath);
        offset = Math.Clamp(offset, 0, text.Length);

        // On a binding path: the bound property, not the element's.
        if (BindingPathLocator.Find(text, offset) is { } binding)
        {
            if (ResolveBinding(targetAssembly, bundle, text, binding) is not { } target)
                return null;
            // The documentation is on the class that declares the property (Foreground: TemplatedControl, not Button).
            if (!bundle.Documentation.TryGetValue($"P:{target.DeclaringFullName}.{target.Property}", out var bindingSummary))
                bundle.Documentation.TryGetValue($"P:{target.OwnerFullName}.{target.Property}", out bindingSummary);
            var bindingSignature = target.PropertyType is null
                ? $"{target.Owner}.{target.Property}"
                : $"{target.Owner}.{target.Property} : {target.PropertyType}";
            return new XamlHover(target, FormatHover(bindingSignature, bindingSummary));
        }

        return ElementHover(targetAssembly, bundle, text, offset) is { } hover ? new XamlHover(null, hover) : null;
    }

    /// <summary>Uses of [Obsolete] types and properties in the file (see <see cref="XamlObsoleteAnalysis"/>).</summary>
    public async Task<IReadOnlyList<LspDiagnostic>> GetObsoleteUsesAsync(string projectPath, string assemblyName, string text, string? outputPath = null, string? assetsPath = null)
    {
        var (targetAssembly, bundle) = await GetMetadataAsync(projectPath, assemblyName, outputPath, assetsPath);
        return await Task.Run(() =>
            XamlObsoleteAnalysis.Find(bundle.Metadata, text, Path.GetFileNameWithoutExtension(targetAssembly)));
    }

    /// <summary>Full names of the project's types (and its references') with any of these short names.</summary>
    public async Task<IReadOnlyList<string>> FindTypesAsync(string projectPath, string assemblyName, IReadOnlyCollection<string> names, string? outputPath = null, string? assetsPath = null)
    {
        var (_, bundle) = await GetMetadataAsync(projectPath, assemblyName, outputPath, assetsPath);
        var found = new List<string>();
        lock (_engineGate)
        {
            foreach (var types in bundle.Metadata.Namespaces.Values)
                foreach (var name in names)
                    if (types.TryGetValue(name, out var type) && type.FullName.Length > 0)
                        found.Add(type.FullName);
        }
        return found;
    }

    /// <summary>The hover for the element or attribute name at the offset (not on a binding path).</summary>
    private string? ElementHover(string targetAssembly, MetadataBundle bundle, string text, int offset)
    {
        var tokenStart = offset;
        var tokenEnd = offset;
        while (tokenStart > 0 && IsXamlNameCharacter(text[tokenStart - 1]))
            tokenStart--;
        while (tokenEnd < text.Length && IsXamlNameCharacter(text[tokenEnd]))
            tokenEnd++;
        if (tokenStart == tokenEnd)
            return null;

        lock (_engineGate)
        {
            _engine.GetCompletions(
                bundle.Metadata, text, tokenEnd, Path.GetFileNameWithoutExtension(targetAssembly));
            var parser = XmlParser.Parse(text.AsMemory(0, tokenEnd));
            var token = text[tokenStart..tokenEnd];

            if (parser.AttributeName is { } attributeName
                && string.Equals(attributeName, token, StringComparison.Ordinal))
            {
                var tagType = _engine.Helper.LookupType(parser.TagName);
                var property = attributeName.Split('.') switch
                {
                    [var declaringType, var propertyName] => _engine.Helper.LookupProperty(declaringType, propertyName),
                    _ => _engine.Helper.LookupProperty(parser.TagName, attributeName)
                };
                if (property is not null)
                {
                    var declaringType = property.DeclaringType?.FullName ?? tagType?.FullName;
                    if (declaringType is not null)
                    {
                        var key = $"P:{declaringType}.{property.Name}";
                        if (!bundle.Documentation.TryGetValue(key, out var summary))
                            bundle.Documentation.TryGetValue($"F:{declaringType}.{property.Name}Property", out summary);
                        var signature = property.Type is null
                            ? $"{declaringType}.{property.Name}"
                            : $"{declaringType}.{property.Name} : {property.Type.FullName}";
                        return FormatHover(signature, summary);
                    }
                }
            }

            if (parser.TagName is not { } tagName
                || tagName.StartsWith("/", StringComparison.Ordinal)
                || (parser.State is not (XmlParser.ParserState.StartElement
                    or XmlParser.ParserState.InsideElement
                    or XmlParser.ParserState.StartAttribute
                    or XmlParser.ParserState.AttributeValue
                    or XmlParser.ParserState.BeforeAttributeValue
                    or XmlParser.ParserState.AfterAttributeValue))) return null;
            {
                var type = _engine.Helper.LookupType(tagName);
                if (type is null) return null;
                bundle.Documentation.TryGetValue($"T:{type.FullName}", out var summary);
                return FormatHover(type.FullName, summary);
            }
        }
    }

    /// <summary>The property the binding path at the offset names, or null (not on a binding path, or not resolvable).</summary>
    public async Task<BindingTarget?> GetBindingTargetAsync(string projectPath, string assemblyName, string text, int offset, string? outputPath = null, string? assetsPath = null)
    {
        if (BindingPathLocator.Find(text, Math.Clamp(offset, 0, text.Length)) is not { } binding)
            return null;
        var (targetAssembly, bundle) = await GetMetadataAsync(projectPath, assemblyName, outputPath, assetsPath);
        return ResolveBinding(targetAssembly, bundle, text, binding);
    }

    private BindingTarget? ResolveBinding(string targetAssembly, MetadataBundle bundle, string text, BindingPathAtCaret binding)
    {
        lock (_engineGate)
        {
            _engine.GetCompletions(bundle.Metadata, text, binding.SegmentStart, Path.GetFileNameWithoutExtension(targetAssembly));

            // Parse to the end of the element's start tag, so an x:DataType written after the binding is seen too.
            var parser = XmlParser.Parse(text.AsMemory(0, StartTagEnd(text, binding.SegmentStart)));
            var (path, segmentIndex) = binding.Resolvable;
            if (_engine.ResolveBindingPathSegment(parser, path, segmentIndex) is not var (owner, property))
                return null;

            var ownerFullName = owner.FullName.Length > 0 ? owner.FullName : owner.Name;
            return new BindingTarget(
                DisplayName(owner), ownerFullName, property.Name,
                property.Type is null ? null : DisplayName(property.Type),
                CompiledLocation(bundle, owner),
                property.DeclaringType is { FullName.Length: > 0 } declaring ? declaring.FullName : ownerFullName);
        }
    }

    /// <summary>
    /// Where the start tag ends (its '&gt;'), from an <paramref name="offset"/> inside one of its attribute values:
    /// past the end of that value, then skipping the other quoted values.
    /// </summary>
    private static int StartTagEnd(string text, int offset)
    {
        var valueEnd = text.IndexOfAny(['"', '\''], offset);
        if (valueEnd < 0)
            return text.Length;

        char? quote = null;
        for (var i = valueEnd + 1; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is not null)
            {
                if (c == quote)
                    quote = null;
            }
            else if (c is '"' or '\'')
                quote = c;
            else if (c == '>')
                return text[i - 1] == '/' ? i - 1 : i;
            else if (c == '<')
                return i;
        }
        return text.Length;
    }

    /// <summary>"ObservableCollection&lt;StartupProjectItem&gt;" rather than a metadata name with `1 and namespaces.</summary>
    private static string DisplayName(MetadataType type)
    {
        var name = type.Name;
        var tick = name.IndexOf('`');
        if (tick < 0)
            return name;

        // Generic: take the arguments from the full name's [[...]] if they're there.
        var arguments = Regex.Matches(type.FullName, @"\[\[?([^\[\],]+)")
            .Select(match => match.Groups[1].Value.Split('.')[^1].Split('`')[0])
            .ToList();
        return name[..tick] + (arguments.Count > 0 ? $"<{string.Join(", ", arguments)}>" : "<...>");
    }

    private static NavigationTarget? CompiledLocation(MetadataBundle bundle, MetadataType type)
    {
        if (type.AssemblyQualifiedName is not { } qualified || GetDefiningAssemblyName(qualified) is not { } assembly)
            return null;
        var assemblyPath = bundle.AssemblyPaths.FirstOrDefault(path =>
            string.Equals(Path.GetFileNameWithoutExtension(path), assembly, StringComparison.OrdinalIgnoreCase));
        return assemblyPath is null ? null : new NavigationTarget(assemblyPath, type.FullName, bundle.DocumentationFiles.GetValueOrDefault(assembly));
    }

    public async Task<NavigationTarget?> GetNavigationTargetAsync(string projectPath, string assemblyName, string text, int caretOffset, string? outputPath = null, string? assetsPath = null)
    {
        var (targetAssembly, bundle) = await GetMetadataAsync(projectPath, assemblyName, outputPath, assetsPath);
        caretOffset = Math.Clamp(caretOffset, 0, text.Length);
        var tokenEnd = caretOffset;
        while (tokenEnd < text.Length && IsXamlNameCharacter(text[tokenEnd]))
            tokenEnd++;

        lock (_engineGate)
        {
            _engine.GetCompletions(
                bundle.Metadata, text, caretOffset, Path.GetFileNameWithoutExtension(targetAssembly));
            var parser = XmlParser.Parse(text.AsMemory(0, tokenEnd));
            if (parser.TagName is not { } tagName)
                return null;

            var type = _engine.Helper.LookupType(tagName);
            if (type?.AssemblyQualifiedName is not { } assemblyQualifiedName)
                return null;

            var definingAssemblyName = GetDefiningAssemblyName(assemblyQualifiedName);
            if (definingAssemblyName is null)
                return null;

            var assemblyPath = bundle.AssemblyPaths.FirstOrDefault(path =>
                string.Equals(
                    Path.GetFileNameWithoutExtension(path),
                    definingAssemblyName,
                    StringComparison.OrdinalIgnoreCase));
            return assemblyPath is null ? null : new NavigationTarget(assemblyPath, type.FullName, bundle.DocumentationFiles.GetValueOrDefault(definingAssemblyName));
        }
    }

    private static string? GetDefiningAssemblyName(string assemblyQualifiedName)
    {
        var genericDepth = 0;
        for (var i = 0; i < assemblyQualifiedName.Length; i++)
        {
            switch (assemblyQualifiedName[i])
            {
                case '[':
                    genericDepth++;
                    break;
                case ']':
                    genericDepth--;
                    break;
                case ',' when genericDepth == 0:
                    return new System.Reflection.AssemblyName(assemblyQualifiedName[(i + 1)..].Trim()).Name;
            }
        }

        return null;
    }

    private async Task<(string AssemblyPath, MetadataBundle Bundle)> GetMetadataAsync(
        string projectPath,
        string assemblyName,
        string? outputPath,
        string? assetsPath)
    {
        var projectKey = Path.GetFullPath(projectPath);
        if (!_builtAssemblies.TryGetValue(projectKey, out var targetAssembly) || !File.Exists(targetAssembly))
            _builtAssemblies[projectKey] = targetAssembly =
                BuiltAssemblies.FindNewest(projectPath, assemblyName, outputPath)
                ?? throw new FileNotFoundException(
                    $"Build '{Path.GetFileName(projectPath)}' first to enable Avalonia XAML completion.");
        var assemblyLastWriteUtc = File.GetLastWriteTimeUtc(targetAssembly);
        var normalizedAssetsPath = string.IsNullOrWhiteSpace(assetsPath)
            ? null
            : Path.GetFullPath(assetsPath, Path.GetDirectoryName(Path.GetFullPath(projectPath))!);
        var assetsLastWriteUtc = normalizedAssetsPath is not null && File.Exists(normalizedAssetsPath)
            ? File.GetLastWriteTimeUtc(normalizedAssetsPath)
            : DateTime.MinValue;
        var entry = _metadata.AddOrUpdate(
            Path.GetFullPath(projectPath),
            _ => CreateEntry(targetAssembly, assemblyLastWriteUtc, normalizedAssetsPath, assetsLastWriteUtc),
            (_, current) => current.AssemblyPath == targetAssembly
                            && current.AssemblyLastWriteUtc == assemblyLastWriteUtc
                            && current.AssetsPath == normalizedAssetsPath
                            && current.AssetsLastWriteUtc == assetsLastWriteUtc
                ? current
                : CreateEntry(targetAssembly, assemblyLastWriteUtc, normalizedAssetsPath, assetsLastWriteUtc));

        return (targetAssembly, await entry.Metadata);
    }

    private MetadataEntry CreateEntry(string assemblyPath, DateTime assemblyLastWriteUtc, string? assetsPath, DateTime assetsLastWriteUtc)
        => new(
            assemblyPath,
            assemblyLastWriteUtc,
            assetsPath,
            assetsLastWriteUtc,
            Task.Run(() =>
            {
                var provider = new DepsJsonFileAssemblyProvider(assemblyPath, assemblyPath);
                var assemblies = provider.GetAssemblies().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var metadata = _reader.GetForTargetAssembly(new StaticAssemblyProvider(assemblies))
                    ?? throw new InvalidOperationException($"Could not read XAML completion metadata from '{assemblyPath}'.");
                var (summaries, documentationFiles) = ReadDocumentation(assemblies, projectAssetsPath: assetsPath);
                return new MetadataBundle(metadata, summaries, assemblies, documentationFiles);
            }));

    private static bool IsXamlNameCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or ':' or '.' or '-';

    private static string FormatHover(string signature, string? summary)
        => string.IsNullOrWhiteSpace(summary) ? signature : $"{signature}{Environment.NewLine}{summary}";

    private static (IReadOnlyDictionary<string, string> Summaries, IReadOnlyDictionary<string, string> Files)
    ReadDocumentation(IEnumerable<string> assemblies, string? projectAssetsPath)
    {
        var summaries = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assemblyPath in assemblies)
        {
            var xmlPath = Path.ChangeExtension(assemblyPath, ".xml");
            if (!File.Exists(xmlPath))
                continue;

            LoadDocumentationFile(xmlPath, summaries);
            files[Path.GetFileNameWithoutExtension(xmlPath)] = xmlPath;
        }


        if (string.IsNullOrWhiteSpace(projectAssetsPath) || !File.Exists(projectAssetsPath)) return (summaries, files);
        {
            try
            {
                using var assets = JsonDocument.Parse(File.ReadAllText(projectAssetsPath));
                var root = assets.RootElement;
                var packageFolders = root.GetProperty("packageFolders").EnumerateObject()
                    .Select(folder => folder.Name).ToArray();
                var libraries = root.GetProperty("libraries");
                foreach (var target in root.GetProperty("targets").EnumerateObject())
                {
                    foreach (var library in target.Value.EnumerateObject())
                    {
                        if (!library.Value.TryGetProperty("runtime", out var runtime)
                            || !libraries.TryGetProperty(library.Name, out var package)
                            || !package.TryGetProperty("path", out var packagePathElement)
                            || packagePathElement.GetString() is not { } packagePath)
                            continue;

                        foreach (var asset in runtime.EnumerateObject())
                        {
                            if (!asset.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                                continue;

                            foreach (var packageFolder in packageFolders)
                            {
                                var xmlPath = Path.ChangeExtension(
                                    Path.Combine(packageFolder, packagePath, asset.Name), ".xml");
                                if (File.Exists(xmlPath))
                                {
                                    LoadDocumentationFile(xmlPath, summaries);
                                    files[Path.GetFileNameWithoutExtension(xmlPath)] = xmlPath;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or XmlException or JsonException)
            {
                Debug.WriteLine(
                    $"[AXAML hover] Could not resolve XML documentation from '{projectAssetsPath}': {ex.Message}");
            }
        }

        return (summaries, files);
    }

    private static void LoadDocumentationFile(string xmlPath, IDictionary<string, string> summaries)
    {
        try
        {
            var document = XDocument.Load(xmlPath);
            foreach (var member in document.Descendants("member"))
            {
                var name = (string?)member.Attribute("name");
                var summary = member.Element("summary")?.Value;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(summary)) continue;
                var cleaned = Regex.Replace(summary, @"\s+", " ").Trim();
                summaries.TryAdd(name, cleaned);
            }
        }
        catch (Exception ex) when (ex is IOException or XmlException)
        {
            Debug.WriteLine($"[AXAML hover] Could not read XML documentation '{xmlPath}': {ex.Message}");
        }
    }

    private sealed class StaticAssemblyProvider(IReadOnlyList<string> assemblies) : IAssemblyProvider
    {
        public IEnumerable<string> GetAssemblies() => assemblies;
    }
}
