using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;

namespace AXamlIDE.PreviewHook;

/// <summary>
/// XAML hot reload inside an app the IDE runs (Visual Studio's XAML Hot Reload for WPF): the IDE sends a saved .axaml
/// file, and every control on screen built from it is filled in again from the new XAML, in place, so it keeps its
/// DataContext and its place in the window. Controls made later use the new XAML too.
///
/// The XAML is compiled by the runtime XAML compiler inside Avalonia's own designer host (Avalonia.Designer.HostApp.dll,
/// from the app's Avalonia package, so always the app's version; the IDE passes its path in AXAMLIDE_XAML_LOADER).
/// Compiled XAML lets a class's InitializeComponent be redirected ("!XamlIlPopulateOverride", which the previewer uses
/// too); we point it at the new XAML.
///
/// Request: "reload pathInProject xaml [before]" (all base64, UTF-8; before: the XAML the app has now, when the IDE
/// knows it, i.e. the file before the save). Answers: "ok count" (controls updated), "skip reason"
/// (nothing to do, base64) or "error line column message" (the XAML doesn't compile; message base64).
/// What's lost on a reload: anything the constructor did after InitializeComponent (event handlers added in code,
/// values set in code), and the state of the controls inside (they're new).
/// </summary>
internal static class HotReload
{
    public const string LoaderVariable = "AXAMLIDE_XAML_LOADER";
    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string OverrideField = "!XamlIlPopulateOverride";

    private static string? _loaderPath;
    private static MethodInfo? _compile;
    private static bool _lookedForCompiler;
    private static readonly Dictionary<Type, string> LastXaml = new();

    // Properties a reload leaves alone on the control being reloaded: set by the app or the user, not by its XAML.
    private static readonly HashSet<string> Kept = new(StringComparer.Ordinal)
    {
        "DataContext", "IsVisible", "Name", "Width", "Height", "ClientSize", "WindowState", "Owner", "Parent"
    };

    public static void Register()
    {
        _loaderPath = Environment.GetEnvironmentVariable(LoaderVariable);
        Environment.SetEnvironmentVariable(LoaderVariable, null);   // not for anything the app starts
    }

    /// <summary>Runs on the UI thread.</summary>
    public static string Reload(string pathInProject64, string xaml64, string? before64, IEnumerable<TopLevel> topLevels)
    {
        var pathInProject = Decode(pathInProject64);
        var xaml = Decode(xaml64);
        var before = before64 is null ? null : Decode(before64);

        string? className;
        try
        {
            className = ClassOf(xaml);
        }
        catch (XmlException ex)
        {
            return Error(ex.LineNumber, ex.LinePosition, ex.Message);
        }
        if (className is null)
            return Skip("It has no x:Class, so there's nothing on screen to update.");
        if (FindType(className) is not { } type)
            return Skip($"{className} isn't in the running app (it's new: run the app again).");
        if (typeof(Application).IsAssignableFrom(type))
            return Skip("App.axaml isn't hot reloaded yet: run the app again.");
        if (!typeof(StyledElement).IsAssignableFrom(type))
            return Skip($"{className} isn't a control.");
        if (Compiler() is not { } compile)
            return Skip("Avalonia's XAML compiler wasn't found (restore the project).");

        // Compiled once, on a stand-in that's never constructed (so its constructor doesn't run), and only then applied:
        // a XAML mistake mustn't leave the controls on screen half emptied.
        var baseUri = new Uri($"avares://{type.Assembly.GetName().Name}/{pathInProject.TrimStart('/')}");
        Action<object> populate;
        try
        {
            populate = Compile(compile, type, xaml, baseUri);
        }
        catch (Exception ex)
        {
            return ErrorFrom(ex);
        }

        // Controls made from now on (a dialog opened again, an item scrolled into view) use the new XAML.
        if (type.GetField(OverrideField, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) is { } field
            && field.FieldType.IsAssignableFrom(typeof(Action<object>)))
            field.SetValue(null, (Action<object>)populate);

        // What to clear first: what this XAML sets on the control, and what the version before it set (the last one
        // applied here, else what the IDE says the app was built from).
        var members = new List<RootMembers>();
        if (RootMembers.Read(xaml) is { } now)
            members.Add(now);
        if ((LastXaml.TryGetValue(type, out var last) ? last : before) is { } previous && RootMembers.Read(previous) is { } old)
            members.Add(old);
        LastXaml[type] = xaml;

        var count = 0;
        foreach (var instance in Instances(type, topLevels))
        {
            try
            {
                Reset(instance, members);
                populate(instance);
                SetNamedFields(instance);
                count++;
            }
            catch (Exception ex)
            {
                return ErrorFrom(ex);
            }
        }
        return "ok " + count.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------ compiling

    /// <summary>The designer host's AvaloniaXamlIlRuntimeCompiler.Load(document, configuration), or null.</summary>
    private static MethodInfo? Compiler()
    {
        if (_lookedForCompiler)
            return _compile;
        _lookedForCompiler = true;
        if (_loaderPath is null || !File.Exists(_loaderPath))
            return null;
        var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(AvaloniaObject).Assembly)
                      ?? System.Runtime.Loader.AssemblyLoadContext.Default;
        var assembly = context.LoadFromAssemblyPath(_loaderPath);
        _compile = assembly.GetType("Avalonia.Markup.Xaml.XamlIl.AvaloniaXamlIlRuntimeCompiler")
            ?.GetMethod("Load", BindingFlags.Public | BindingFlags.Static,
                [typeof(RuntimeXamlLoaderDocument), typeof(RuntimeXamlLoaderConfiguration)]);
        return _compile;
    }

    /// <summary>
    /// Compiles the XAML for <paramref name="type"/> and gives back its populate method (what InitializeComponent
    /// runs). Throws the compiler's exception when the XAML has a mistake.
    /// </summary>
    private static Action<object> Compile(MethodInfo compile, Type type, string xaml, Uri baseUri)
    {
        var generated = GeneratedAssembly(compile);
        var before = new HashSet<Type>(TypesIn(generated));

        // The compiler fills in the root instance as soon as it has compiled: give it one that's never constructed. Filling
        // it in fails at once (it has no property store), which is fine: by then the compiled type exists.
        var standIn = RuntimeHelpers.GetUninitializedObject(type);
        var document = new RuntimeXamlLoaderDocument(baseUri, standIn, xaml);
        var configuration = new RuntimeXamlLoaderConfiguration
        {
            LocalAssembly = type.Assembly,
            UseCompiledBindingsByDefault = UsesCompiledBindings(type.Assembly)
        };
        // Newer Avalonia: control → XAML line, for the Live Visual Tree and click-to-code.
        typeof(RuntimeXamlLoaderConfiguration).GetProperty("CreateSourceInfo")?.SetValue(configuration, true);

        Exception? failure = null;
        try
        {
            compile.Invoke(null, [document, configuration]);
        }
        catch (TargetInvocationException ex)
        {
            failure = ex.InnerException ?? ex;
        }

        generated ??= GeneratedAssembly(compile);
        var method = TypesIn(generated)
            .Where(t => !before.Contains(t) && t.Name.StartsWith("Builder_", StringComparison.Ordinal))
            .Select(t => t.GetMethod("__AvaloniaXamlIlPopulate", BindingFlags.Public | BindingFlags.Static))
            .FirstOrDefault(m => m?.GetParameters() is [_, var target] && target.ParameterType == type);
        if (method is null)
            throw failure ?? new InvalidOperationException("The XAML compiled, but its result wasn't found.");

        var serviceProvider = RootServiceProvider();
        return target => method.Invoke(null, [serviceProvider(), target]);
    }

    /// <summary>The types made so far: a compile that failed leaves types that were never finished, which can't be loaded.</summary>
    private static IEnumerable<Type> TypesIn(Assembly? assembly)
    {
        if (assembly is null)
            return [];
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
    }

    /// <summary>The compiler's dynamic assembly, once it has made it (on its first compile).</summary>
    private static Assembly? GeneratedAssembly(MethodInfo compile)
        => compile.DeclaringType?.GetField("_sreAsm", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) as Assembly;

    /// <summary>XamlIlRuntimeHelpers.CreateRootServiceProvider(V3/V2…)(null): what compiled XAML passes to populate.</summary>
    private static Func<object?> RootServiceProvider()
    {
        var helpers = typeof(AvaloniaXamlLoader).Assembly.GetType("Avalonia.Markup.Xaml.XamlIl.Runtime.XamlIlRuntimeHelpers");
        var create = helpers?.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name.StartsWith("CreateRootServiceProvider", StringComparison.Ordinal) && m.GetParameters().Length == 1)
            .OrderByDescending(m => m.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        return create is null ? () => null : () => create.Invoke(null, [null]);
    }

    private static bool UsesCompiledBindings(Assembly assembly)
        => assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
               .FirstOrDefault(a => a.Key == "AvaloniaUseCompiledBindingsByDefault")?.Value is { } value
           && bool.TryParse(value, out var on) && on;

    // ------------------------------------------------------------------ applying

    /// <summary>Every control of exactly this type in the app's windows (and popups): a subclass has XAML of its own.</summary>
    private static List<StyledElement> Instances(Type type, IEnumerable<TopLevel> topLevels)
    {
        var roots = new List<object>(topLevels);
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            roots.AddRange(desktop.Windows);
        else if (Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime { MainView: { } view })
            roots.Add(view);

        var found = new List<StyledElement>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<object>(roots);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (!seen.Add(next))
                continue;
            if (next.GetType() == type && next is StyledElement element)
                found.Add(element);
            if (next is Visual visual)
                foreach (var child in visual.GetVisualChildren())
                    pending.Push(child);
            if (next is ILogical logical)
                foreach (var child in logical.GetLogicalChildren())
                    pending.Push(child);
        }
        return found;
    }

    /// <summary>
    /// Takes away what the old XAML set on the control itself, so the new XAML starts clean: adding a resource twice
    /// would throw, and a property taken out of the XAML should go back to its default. Only what the control's own
    /// XAML sets (in this version or the one before), so what its parent's XAML set on it (Grid.Row, Margin) stays.
    /// </summary>
    private static void Reset(StyledElement element, IEnumerable<RootMembers> xamls)
    {
        var type = element.GetType();
        foreach (var members in xamls)
        {
            foreach (var (owner, name) in members.Names)
                Clear(element, owner is null || owner == members.RootName || owner == type.Name ? null : owner, name);
            if (members.HasContent && ContentProperty(type) is { } content)
                Clear(element, null, content);
        }
    }

    private static void Clear(StyledElement element, string? attachedOwner, string name)
    {
        if (Kept.Contains(name) && attachedOwner is null)
            return;
        AvaloniaProperty? property = attachedOwner is null
            ? AvaloniaPropertyRegistry.Instance.FindRegistered(element, name)
            : AttachedOwner(attachedOwner) is { } ownerType
                ? AvaloniaPropertyRegistry.Instance.GetRegisteredAttached(ownerType).FirstOrDefault(p => p.Name == name)
                : null;
        // A collection (Styles, Resources, KeyBindings, Children, Interaction.Behaviors...) is emptied: XAML adds to it.
        var value = property is not null
            ? element.GetValue(property)
            : attachedOwner is null ? element.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)?.GetValue(element) : null;
        switch (value)
        {
            case Avalonia.Controls.IResourceDictionary resources:
                resources.Clear();
                resources.MergedDictionaries.Clear();
                return;
            case System.Collections.IDictionary dictionary when !dictionary.IsReadOnly:
                dictionary.Clear();
                return;
            case System.Collections.IList list when !list.IsReadOnly:
                list.Clear();
                return;
        }
        if (property is { IsReadOnly: false, IsDirect: false })
            element.ClearValue(property);
    }

    /// <summary>The property a control's child elements go into ([Content]: Content, Child, Children...).</summary>
    private static string? ContentProperty(Type type)
    {
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
            foreach (var property in current.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                if (property.IsDefined(typeof(Avalonia.Metadata.ContentAttribute), inherit: true))
                    return property.Name;
        return null;
    }

    private static readonly Dictionary<string, Type?> Owners = new(StringComparer.Ordinal);

    /// <summary>An attached property's owner (Grid, ToolTip, Interaction...) by its short name, from the app's assemblies.</summary>
    private static Type? AttachedOwner(string name)
    {
        if (Owners.TryGetValue(name, out var known))
            return known;
        Type? found = null;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic)
                continue;
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t is not null).ToArray()!;
            }
            found = types.FirstOrDefault(t => t.Name == name && AvaloniaPropertyRegistry.Instance.GetRegisteredAttached(t).Count > 0);
            if (found is not null)
                break;
        }
        return Owners[name] = found;
    }

    /// <summary>What a XAML file's root element sets on itself: attributes and Owner.Property elements, and whether it has content.</summary>
    private sealed record RootMembers(string RootName, List<(string? Owner, string Name)> Names, bool HasContent)
    {
        public static RootMembers? Read(string xaml)
        {
            try
            {
                using var reader = XmlReader.Create(new StringReader(xaml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                while (reader.NodeType != XmlNodeType.Element && reader.Read()) { }
                if (reader.NodeType != XmlNodeType.Element)
                    return null;
                var root = reader.LocalName;
                var names = new List<(string?, string)>();
                var hasContent = false;
                if (reader.MoveToFirstAttribute())
                {
                    do
                    {
                        if (reader.Prefix.Length == 0 && reader.LocalName != "xmlns")
                            names.Add(Split(reader.LocalName));
                    } while (reader.MoveToNextAttribute());
                    reader.MoveToElement();
                }
                if (reader.IsEmptyElement)
                    return new RootMembers(root, names, false);
                var depth = reader.Depth;
                reader.Read();
                while (!reader.EOF && reader.Depth > depth)
                {
                    if (reader.Depth == depth + 1 && reader.NodeType == XmlNodeType.Element)
                    {
                        if (reader.LocalName.Contains('.'))
                            names.Add(Split(reader.LocalName));
                        else
                            hasContent = true;
                        reader.Skip();   // to the node after this element
                        continue;
                    }
                    if (reader.Depth == depth + 1 && reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                        hasContent = true;
                    reader.Read();
                }
                return new RootMembers(root, names, hasContent);
            }
            catch (XmlException)
            {
                return null;
            }
        }

        private static (string?, string) Split(string name)
            => name.LastIndexOf('.') is var dot and > 0 ? (name[..dot], name[(dot + 1)..]) : (null, name);
    }

    /// <summary>The fields Avalonia's generator made for x:Name (or written by hand with the same name), pointed at the new controls.</summary>
    private static void SetNamedFields(StyledElement element)
    {
        if (NameScope.GetNameScope(element) is not { } scope)
            return;
        foreach (var field in element.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            if (!field.IsInitOnly && scope.Find(field.Name) is { } named && field.FieldType.IsInstanceOfType(named))
                field.SetValue(element, named);
    }

    // ------------------------------------------------------------------ helpers

    private static string? ClassOf(string xaml)
    {
        using var reader = XmlReader.Create(new StringReader(xaml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        while (reader.Read())
            if (reader.NodeType == XmlNodeType.Element)
                return reader.GetAttribute("Class", XamlNamespace);
        return null;
    }

    private static Type? FindType(string fullName)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            if (!assembly.IsDynamic && assembly.GetType(fullName, throwOnError: false) is { } type)
                return type;
        return null;
    }

    private static string ErrorFrom(Exception ex)
    {
        while (ex is TargetInvocationException { InnerException: { } inner })
            ex = inner;
        // XamlParseException / XamlLoadException (and XamlX's own) carry LineNumber and LinePosition.
        int Read(string name) => ex.GetType().GetProperty(name)?.GetValue(ex) is int value ? value : 0;
        return Error(Read("LineNumber"), Read("LinePosition"), ex.Message);
    }

    private static string Error(int line, int column, string message)
        => FormattableString.Invariant($"error {line} {column} {Encode(message)}");

    private static string Skip(string reason) => "skip " + Encode(reason);

    private static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    private static string Decode(string base64) => Encoding.UTF8.GetString(Convert.FromBase64String(base64));
}
