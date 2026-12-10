using System.Collections.Generic;
using System.IO;
using System.Linq;
using AXamlIDE.CompletionEngine.AssemblyMetadata;
using dnlib.DotNet;

namespace AXamlIDE.CompletionEngine;

    public class DnlibMetadataProvider : IMetadataProvider
    {
        public IMetadataReaderSession GetMetadata(IEnumerable<string> paths)
        {
            return new DnlibMetadataProviderSession([.. paths]);
        }
    }

    internal class DnlibMetadataProviderSession : IMetadataReaderSession
    {
        private readonly ModuleContext _modCtx;
        private readonly Dictionary<ITypeDefOrRef, ITypeDefOrRef> _baseTypes = [];
        private readonly Dictionary<ITypeDefOrRef, TypeDef> _baseTypeDefs = [];
        private readonly Dictionary<TypeDef, (List<TypeSig> Sigs, List<string> Names)> _hierarchies = [];
        public string? TargetAssemblyName { get; private set; }
        public IReadOnlyCollection<IAssemblyInformation> Assemblies { get; }
        public DnlibMetadataProviderSession(string[] directoryPath)
        {
            var asmResolver = new AssemblyResolver()
            {
                EnableTypeDefCache = false,
                UseGAC = false
            };
            var resolver = new Resolver(asmResolver)
            {
                ProjectWinMDRefs = false
            };
            _modCtx = new ModuleContext(asmResolver, resolver);
            asmResolver.DefaultModuleContext = _modCtx;

            if (directoryPath == null || directoryPath.Length == 0)
            {
                TargetAssemblyName = null;
                Assemblies = [];
            }
            else
            {
                TargetAssemblyName = System.Reflection.AssemblyName.GetAssemblyName(directoryPath[0]).ToString();
                Assemblies = LoadAssemblies(_modCtx, directoryPath).Select(a => new AssemblyWrapper(a, this)).ToList();
            }
        }

        public bool IsTargetAssembly(IAssembly? assembly)
            => assembly is AssemblyDef def && def.GetFullNameWithPublicKeyToken() == TargetAssemblyName;

        public TypeDef? GetTypeDef(ITypeDefOrRef type)
        {
            switch (type)
            {
                case null:
                    return null;
                case TypeDef typeDef:
                    return typeDef;
            }

            if (_baseTypeDefs.TryGetValue(type, out var baseType))
            {
                return baseType;
            }
            else
            {
                return _baseTypeDefs[type] = type.ResolveTypeDef();
            }
        }

        public ITypeDefOrRef GetBaseType(ITypeDefOrRef type)
        {
            if (_baseTypes.TryGetValue(type, out var baseType))
            {
                return baseType;
            }
            else
            {
                return _baseTypes[type] = type.GetBaseType();
            }

        }

        /// <summary>
        /// The type, then each base class, each followed by the interfaces it declares, with generic parameters
        /// replaced by the arguments given further down (Controls : AvaloniaList&lt;Control&gt; gives
        /// ICollection&lt;Control&gt;, not ICollection&lt;T&gt;), and their full names.
        /// Cached per type: every control repeats its base classes' list.
        /// </summary>
        public (List<TypeSig> Sigs, List<string> Names) GetHierarchy(TypeDef type)
        {
            if (_hierarchies.TryGetValue(type, out var cached))
                return cached;
            _hierarchies[type] = ([], []); // stops a loop in broken metadata
            return _hierarchies[type] = WalkHierarchy(type, type.ToTypeSig(), null, depth: 0);
        }

        /// <summary>
        /// The hierarchy of a type as written, generic arguments included: ObservableCollection&lt;DataGridColumn&gt;
        /// gives ICollection&lt;DataGridColumn&gt;. Just the type itself when it can't be resolved (the .NET
        /// framework's own assemblies aren't loaded, so List&lt;X&gt; isn't).
        /// </summary>
        public List<TypeSig> GetHierarchy(TypeSig sig)
        {
            if (sig is GenericInstSig generic)
                return GetTypeDef(generic.GenericType.TypeDefOrRef) is { } genericDef
                    ? WalkHierarchy(genericDef, sig, generic.GenericArguments, depth: 0).Sigs
                    : [sig];
            return sig.ToTypeDefOrRef() is { } typeRef && GetTypeDef(typeRef) is { } def ? GetHierarchy(def).Sigs : [sig];
        }

        /// <summary>
        /// What a collection with this hierarchy takes as items: the typed item types; "System.Object" for an
        /// untyped list or a dictionary (keyed resources); none when it isn't a collection.
        /// </summary>
        public static IEnumerable<string> CollectionItemTypeNames(IEnumerable<TypeSig> hierarchy)
        {
            // A typed collection usually implements the untyped IList too (AvaloniaList<T> does): the typed
            // item type wins.
            var typedItems = new HashSet<string>();
            var untyped = false;
            foreach (var sig in hierarchy)
            {
                if (sig is GenericInstSig generic)
                {
                    switch (generic.GenericType.FullName)
                    {
                        case "System.Collections.Generic.ICollection`1":
                        case "Avalonia.Metadata.IAddChild`1":
                        // The framework's collections, named because their assemblies aren't loaded to walk
                        case "System.Collections.Generic.IList`1":
                        case "System.Collections.Generic.List`1":
                        case "System.Collections.Generic.HashSet`1":
                        case "System.Collections.Generic.ISet`1":
                        case "System.Collections.ObjectModel.Collection`1":
                        case "System.Collections.ObjectModel.ObservableCollection`1":
                            var item = generic.GenericArguments[0];
                            if (item is GenericSig)
                                untyped = true;
                            else
                                typedItems.Add(item.FullName);
                            break;
                        case "System.Collections.Generic.IDictionary`2":
                        case "System.Collections.Generic.Dictionary`2":
                            return ["System.Object"];
                    }
                }
                else if (sig.FullName is "System.Collections.IDictionary")
                {
                    return ["System.Object"];
                }
                else if (sig.FullName is "System.Collections.IList" or "Avalonia.Metadata.IAddChild")
                {
                    untyped = true;
                }
            }
            return typedItems.Count > 0 ? typedItems : untyped ? ["System.Object"] : [];
        }

        private (List<TypeSig> Sigs, List<string> Names) WalkHierarchy(TypeDef def, TypeSig sig, IList<TypeSig>? arguments, int depth)
        {
            List<TypeSig> sigs = [sig];
            foreach (var implemented in def.Interfaces)
                sigs.Add(Substitute(implemented.Interface.ToTypeSig(), arguments));
            var names = sigs.Select(s => s.FullName).ToList();

            if (depth < 32 && def.BaseType is { } baseType)
            {
                var baseSig = Substitute(baseType.ToTypeSig(), arguments);
                if (GetTypeDef(baseType) is not { } baseDef)
                {
                    sigs.Add(baseSig);
                    names.Add(baseSig.FullName);
                }
                else
                {
                    // Only a generic base (AvaloniaList<Control>) depends on the arguments; the rest are shared
                    var (baseSigs, baseNames) = baseSig is GenericInstSig generic
                        ? WalkHierarchy(baseDef, baseSig, generic.GenericArguments, depth + 1)
                        : GetHierarchy(baseDef);
                    sigs.AddRange(baseSigs);
                    names.AddRange(baseNames);
                }
            }
            return (sigs, names);
        }

        private static TypeSig Substitute(TypeSig sig, IList<TypeSig>? arguments)
        {
            if (arguments is null)
                return sig;
            return sig switch
            {
                GenericVar variable when variable.Number < arguments.Count => arguments[(int)variable.Number],
                GenericInstSig generic => new GenericInstSig(generic.GenericType,
                    generic.GenericArguments.Select(argument => Substitute(argument, arguments)).ToList()),
                _ => sig,
            };
        }

        private static List<AssemblyDef> LoadAssemblies(ModuleContext context, string[] lst)
        {
            var asmResovler = (AssemblyResolver)context.AssemblyResolver;

            foreach (var path in lst)
                asmResovler.PreSearchPaths.Add(path);

            List<AssemblyDef> assemblies = [];

            foreach (var asm in lst)
            {
                try
                {
                    var creationOptions = new ModuleCreationOptions(context)
                    {
                        TryToLoadPdbFromDisk = false
                    };
                    var def = AssemblyDef.Load(File.ReadAllBytes(asm), creationOptions);
                    asmResovler.AddToCache(def);
                    assemblies.Add(def);
                }
                catch
                {
                    //Ignore
                }
            }

            return assemblies;
        }

        public void Dispose()
        {
            _baseTypes.Clear();
            _baseTypeDefs.Clear();
            _hierarchies.Clear();
            ((AssemblyResolver)_modCtx.AssemblyResolver).Clear();
        }
    }
