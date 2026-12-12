using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

// Ca (afferent) and Ce (efferent), I, A, D per unit (case 0004 R-030). A unit
// is either a non-test project (its AssemblyName) or a manifest module.
// Own types are types declared in a non-test project; BCL and package types
// never count, otherwise Ce inflates by the same amount for every unit.
// Tests and generated trees are out.
//
// Type attribution to a unit:
//   - Project: the type's declaring project's AssemblyName.
//   - Module: the first manifest module whose patterns match the type's
//     containing namespace; types whose namespace matches no module are
//     not in any module row (the brief).
// A type is therefore in exactly one project and zero or one modules.
// Partial types are one symbol in the symbol model regardless of how many
// parts declare it.
//
// For each use of an own symbol, we look at the source type's unit and the
// target type's unit:
//   - if source.project != target.project: source.project.Ce += 1,
//     target.project.Ca += 1 (a distinct own type using a type in another
//     project, deduped by the type's documentation id).
//   - if both belong to modules M1 and M2 (different): M1.Ce += 1,
//     M2.Ca += 1. Same-module uses are internal and do not contribute.
//
// A = (interfaces + abstract classes) / named types in the unit (static
// classes count as concrete; the brief). I = Ce / (Ca + Ce); "-" when the
// sum is 0. D = |A + I - 1|. Numbers: two decimals, invariant culture.
// Rows sorted by D descending, then unit name ordinal.
internal static class UseBasedMetrics
{
    internal sealed record Row(string Unit, int NamedTypes, int AbstractTypes, int Ca, int Ce, double? Instability, double? Abstractness, double? Distance);

    internal sealed record Report(IReadOnlyList<Row> Projects, IReadOnlyList<Row> Modules);

    public static Report Compute(
        LoadedSolution loaded,
        ImmutableArray<ManifestModule> modules,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loaded);

        OwnTypeIndex own = OwnTypeIndex.Build(loaded, modules, cancellationToken);

        AccumulateUses(loaded, own, cancellationToken);

        List<Row> projectRows = [with(own.ProjectUnits.Count)];
        foreach (UnitState state in own.ProjectUnits.Values)
        {
            projectRows.Add(BuildRow(state));
        }

        List<Row> moduleRows = [];
        foreach (UnitState state in own.ModuleUnits.Values)
        {
            if (state.NamedTypes.Count is 0)
            {
                continue;
            }

            moduleRows.Add(BuildRow(state));
        }

        return new Report(Sort(projectRows), Sort(moduleRows));
    }

    private static void AccumulateUses(
        LoadedSolution loaded,
        OwnTypeIndex own,
        CancellationToken cancellationToken)
    {
        foreach (LoadedProject project in loaded.Projects)
        {
            if (project.IsTestProject)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            ProjectTreeWalker.ForEachNonGeneratedTree(project, loaded, (tree, model) =>
            {
                foreach (Use use in UseWalker.Walk(tree, model, cancellationToken))
                {
                    Contribute(use, model, own, cancellationToken);
                }
            }, cancellationToken);
        }
    }

    private static void Contribute(
        Use use,
        SemanticModel model,
        OwnTypeIndex own,
        CancellationToken cancellationToken)
    {
        OwnTypeInfo? sourceInfo = own.ResolveSource(use, model, cancellationToken);
        OwnTypeInfo? targetInfo = own.ResolveTarget(use.Used);
        if (sourceInfo is null || targetInfo is null)
        {
            return;
        }

        // Project Ca/Ce is a cross-project count: a use whose source and
        // target are declared in the same project is internal and contributes
        // nothing.
        if (!string.Equals(sourceInfo.Project, targetInfo.Project, StringComparison.Ordinal))
        {
            if (own.ProjectUnits.TryGetValue(sourceInfo.Project, out UnitState? sourceProject))
            {
                _ = sourceProject.EfferentTypeIds.Add(targetInfo.TypeId);
            }

            if (own.ProjectUnits.TryGetValue(targetInfo.Project, out UnitState? targetProject))
            {
                _ = targetProject.AfferentTypeIds.Add(sourceInfo.TypeId);
            }
        }

        // Module Ca/Ce is a cross-module count that runs inside one project
        // too: a manifest module is a namespace unit, not a project unit.
        // A type in no module still counts as an own type outside the
        // module on the other side of the use, so the side that has a
        // module gets a hit. Only when both sides are in no module, or both
        // are in the same module, does the use add nothing.
        string? sourceModule = sourceInfo.Module;
        string? targetModule = targetInfo.Module;
        ContributeAcrossModules(own, sourceModule, targetModule, sourceInfo.TypeId, targetInfo.TypeId);
    }

    // Different modules only; the helper covers the "one side has no module"
    // case by no-opping on null.
    private static void ContributeAcrossModules(
        OwnTypeIndex own,
        string? sourceModule,
        string? targetModule,
        string sourceTypeId,
        string targetTypeId)
    {
        if (string.Equals(sourceModule, targetModule, StringComparison.Ordinal))
        {
            return;
        }

        ContributeToModule(own, sourceModule, targetTypeId, isEfferent: true);
        ContributeToModule(own, targetModule, sourceTypeId, isEfferent: false);
    }

    private static void ContributeToModule(OwnTypeIndex own, string? moduleName, string typeId, bool isEfferent)
    {
        if (moduleName is null)
        {
            return;
        }

        if (!own.ModuleUnits.TryGetValue(moduleName, out UnitState? unit))
        {
            return;
        }

        if (isEfferent)
        {
            _ = unit.EfferentTypeIds.Add(typeId);
        }
        else
        {
            _ = unit.AfferentTypeIds.Add(typeId);
        }
    }

    private static Row BuildRow(UnitState state)
    {
        int ca = state.AfferentTypeIds.Count;
        int ce = state.EfferentTypeIds.Count;
        int named = state.NamedTypes.Count;
        int abstractCount = state.AbstractTypeIds.Count;

        double? abstractness = named > 0 ? (double)abstractCount / named : null;
        double? instability = (ca + ce) > 0 ? (double)ce / (ca + ce) : null;
        double? distance = abstractness is { } a && instability is { } i
            ? Math.Abs(a + i - 1.0)
            : null;

        return new Row(
            state.Unit,
            NamedTypes: named,
            AbstractTypes: abstractCount,
            Ca: ca,
            Ce: ce,
            Instability: instability,
            Abstractness: abstractness,
            Distance: distance);
    }

    private static List<Row> Sort(List<Row> rows)
    {
        rows.Sort(static (a, b) =>
        {
            int byDistance = CompareDistanceDesc(a.Distance, b.Distance);
            if (byDistance is not 0)
            {
                return byDistance;
            }

            return string.CompareOrdinal(a.Unit, b.Unit);
        });
        return rows;
    }

    private static int CompareDistanceDesc(double? left, double? right)
    {
        bool leftMissing = left is null;
        bool rightMissing = right is null;
        if (leftMissing && rightMissing)
        {
            return 0;
        }

        if (leftMissing)
        {
            return 1;
        }

        if (rightMissing)
        {
            return -1;
        }

        return right!.Value.CompareTo(left!.Value);
    }

    private sealed class UnitState
    {
        public UnitState(string unit)
        {
            Unit = unit;
            NamedTypes = [with(StringComparer.Ordinal)];
            AbstractTypeIds = [with(StringComparer.Ordinal)];
            AfferentTypeIds = [with(StringComparer.Ordinal)];
            EfferentTypeIds = [with(StringComparer.Ordinal)];
        }

        public string Unit { get; }

        public HashSet<string> NamedTypes { get; }

        public HashSet<string> AbstractTypeIds { get; }

        public HashSet<string> AfferentTypeIds { get; }

        public HashSet<string> EfferentTypeIds { get; }
    }

    // One walk that gathers the owning project, the declared (innermost) type's
    // documentation id, the namespace of the outermost containing type (for
    // module matching), and whether the type is abstract or an interface.
    // The type id (T:...) is keyed by documentation id in `TypeIdInfo`, so
    // the use-walk can do a single lookup per source type (resolved through
    // the syntax tree's enclosing BaseTypeDeclarationSyntax) and per
    // UsedSymbol.
    //
    // A nested type like `Outer.Inner` keeps its own id and its own
    // abstractness; the outermost type's namespace is what module matching
    // uses, because a nested type is declared inside its outermost type and
    // shares that type's `ContainingNamespace`. Both `Outer` and
    // `Outer.Inner` end up in the module that owns their outermost type.
    private sealed class OwnTypeIndex
    {
        private readonly Dictionary<string, TypeIdInfo> _byTypeId = [with(StringComparer.Ordinal)];
        private readonly Dictionary<string, OwnTypeInfo?> _sourceCache = [with(StringComparer.Ordinal)];
        private readonly Dictionary<string, OwnTypeInfo?> _targetCache = [with(StringComparer.Ordinal)];
        private readonly ImmutableArray<ManifestModule> _modules;
        private readonly LoadedSolution _loaded;

        private OwnTypeIndex(LoadedSolution loaded, ImmutableArray<ManifestModule> modules)
        {
            _modules = modules;
            _loaded = loaded;
        }

        public IReadOnlyDictionary<string, UnitState> ProjectUnits { get; private set; } = new Dictionary<string, UnitState>(StringComparer.Ordinal);

        public IReadOnlyDictionary<string, UnitState> ModuleUnits { get; private set; } = new Dictionary<string, UnitState>(StringComparer.Ordinal);

        public static OwnTypeIndex Build(LoadedSolution loaded, ImmutableArray<ManifestModule> modules, CancellationToken cancellationToken)
        {
            OwnTypeIndex index = new(loaded, modules);
            Dictionary<string, UnitState> projectUnits = [with(StringComparer.Ordinal)];
            Dictionary<string, UnitState> moduleUnits = [with(StringComparer.Ordinal)];
            foreach (ManifestModule module in modules)
            {
                moduleUnits[module.Name] = new UnitState(module.Name);
            }

            foreach (LoadedProject project in loaded.Projects)
            {
                if (project.IsTestProject)
                {
                    continue;
                }

                _ = projectUnits.TryAdd(project.AssemblyName, new UnitState(project.AssemblyName));
                IndexProjectTypes(index, projectUnits, moduleUnits, project, modules, cancellationToken);
            }

            index.ProjectUnits = projectUnits;
            index.ModuleUnits = moduleUnits;
            return index;
        }

        private static void IndexProjectTypes(
            OwnTypeIndex index,
            Dictionary<string, UnitState> projectUnits,
            Dictionary<string, UnitState> moduleUnits,
            LoadedProject project,
            ImmutableArray<ManifestModule> modules,
            CancellationToken cancellationToken)
        {
            ProjectTreeWalker.ForEachNonGeneratedTree(project, index._loaded, (tree, model) =>
            {
                SyntaxNode root = tree.GetRoot(cancellationToken);
                foreach (BaseTypeDeclarationSyntax typeDecl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
                {
                    IndexTypeDeclaration(index, projectUnits, moduleUnits, project, modules, model, typeDecl, cancellationToken);
                }
            }, cancellationToken);
        }

        private static void IndexTypeDeclaration(
            OwnTypeIndex index,
            Dictionary<string, UnitState> projectUnits,
            Dictionary<string, UnitState> moduleUnits,
            LoadedProject project,
            ImmutableArray<ManifestModule> modules,
            SemanticModel model,
            BaseTypeDeclarationSyntax typeDecl,
            CancellationToken cancellationToken)
        {
            if (model.GetDeclaredSymbol(typeDecl, cancellationToken) is not INamedTypeSymbol named)
            {
                return;
            }

            // The id and the abstractness follow the declared (innermost)
            // type: `Outer.Inner` is its own type for Ce/Ca attribution and
            // abstractness, with its own documentation id. The namespace
            // follows the outermost containing type because a nested type
            // does not introduce a new namespace, and module membership is
            // namespace-based (the brief).
            string? id = named.GetDocumentationCommentId();
            if (string.IsNullOrEmpty(id))
            {
                return;
            }

            string ns = Outermost(named).ContainingNamespace is { IsGlobalNamespace: false } nsSym
                ? nsSym.ToDisplayString()
                : string.Empty;
            bool isAbstract = named.IsAbstract || named.TypeKind is TypeKind.Interface;
            index._byTypeId[id] = new TypeIdInfo(id, project.AssemblyName, ns, isAbstract);

            if (projectUnits.TryGetValue(project.AssemblyName, out UnitState? projectState))
            {
                AddTypeToState(projectState, id, isAbstract);
            }

            string? moduleName = ResolveModuleName(ns, modules);
            AddTypeToModuleIfPresent(moduleUnits, moduleName, id, isAbstract);
        }

        private static void AddTypeToState(UnitState state, string id, bool isAbstract)
        {
            _ = state.NamedTypes.Add(id);
            if (!isAbstract)
            {
                return;
            }

            _ = state.AbstractTypeIds.Add(id);
        }

        private static void AddTypeToModuleIfPresent(Dictionary<string, UnitState> moduleUnits, string? moduleName, string id, bool isAbstract)
        {
            if (moduleName is null)
            {
                return;
            }

            if (!moduleUnits.TryGetValue(moduleName, out UnitState? moduleState))
            {
                return;
            }

            AddTypeToState(moduleState, id, isAbstract);
        }

        private static string? ResolveModuleName(string ns, ImmutableArray<ManifestModule> modules)
        {
            foreach (ManifestModule candidate in modules)
            {
                foreach (NamespacePattern pattern in candidate.Patterns)
                {
                    if (pattern.Matches(ns))
                    {
                        return candidate.Name;
                    }
                }
            }

            return null;
        }

        // Resolves a `Use` to the source unit info; caches per-type to keep
        // the use walk O(uses + own types). A use whose source is not own
        // yields null (the brief: BCL and package sources do not count).
        //
        // The source is the type that CONTAINS the use statement, not the
        // type that DECLARES the referenced member. `use.Symbol.ContainingType`
        // is the latter for member references (Foo.Bar(): Bar is declared in
        // Foo, the use is in Lint.Foo), and resolving to it makes every
        // cross-project use look like source==target in the same project,
        // contributing nothing.
        public OwnTypeInfo? ResolveSource(Use use, SemanticModel model, CancellationToken cancellationToken)
        {
            INamedTypeSymbol? sourceType = SourceTypeOf(use, model, cancellationToken);
            if (sourceType is null)
            {
                return null;
            }

            string? id = sourceType.GetDocumentationCommentId();
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }

            string cacheKey = "S|" + id;
            if (_sourceCache.TryGetValue(cacheKey, out OwnTypeInfo? cached))
            {
                return cached;
            }

            OwnTypeInfo? info = ResolveTypeId(id);
            _sourceCache[cacheKey] = info;
            return info;
        }

        private static INamedTypeSymbol? SourceTypeOf(Use use, SemanticModel model, CancellationToken cancellationToken)
        {
            SyntaxTree? sourceTree = use.Location.SourceTree;
            if (sourceTree is null)
            {
                return null;
            }

            SyntaxNode root = sourceTree.GetRoot(cancellationToken);
            SyntaxNode node = root.FindNode(use.Location.SourceSpan);
            for (SyntaxNode? current = node; current is not null; current = current.Parent)
            {
                if (current is BaseTypeDeclarationSyntax typeDecl
                    && model.GetDeclaredSymbol(typeDecl, cancellationToken) is INamedTypeSymbol named)
                {
                    // The innermost enclosing type declaration: a use
                    // inside `Outer.Inner` is attributed to `Outer.Inner`,
                    // not to `Outer`.
                    return named;
                }
            }

            return null;
        }

        public OwnTypeInfo? ResolveTarget(UsedSymbol used)
        {
            string id = used.DocumentationId ?? string.Empty;
            if (id.Length is 0)
            {
                return null;
            }

            if (_targetCache.TryGetValue(id, out OwnTypeInfo? cached))
            {
                return cached;
            }

            // UsedSymbol.ContainingTypeIds lists containing types from the
            // innermost to the outermost. Pick the outermost one that maps
            // to an own type in the index. That attribute is what matters
            // for Ce/Ca: a member's Ce attribute belongs to the type that
            // declares it. When the used symbol is itself a method, the
            // documentation id starts with `M:...` and the first containing
            // type id is the right one; for a property/field/event, the
            // outermost id (the type that owns the member) is the relevant
            // one.
            for (int i = used.ContainingTypeIds.Length - 1; i >= 0; i--)
            {
                string containingId = used.ContainingTypeIds[i];
                if (string.IsNullOrEmpty(containingId))
                {
                    continue;
                }

                if (_byTypeId.ContainsKey(containingId))
                {
                    OwnTypeInfo? info = ResolveTypeId(containingId);
                    _targetCache[id] = info;
                    return info;
                }
            }

            _targetCache[id] = null;
            return null;
        }

        private OwnTypeInfo? ResolveTypeId(string typeId)
        {
            if (!_byTypeId.TryGetValue(typeId, out TypeIdInfo? entry))
            {
                return null;
            }

            string? module = null;
            foreach (ManifestModule candidate in _modules)
            {
                foreach (NamespacePattern pattern in candidate.Patterns)
                {
                    if (pattern.Matches(entry.Namespace))
                    {
                        module = candidate.Name;
                        break;
                    }
                }

                if (module is not null)
                {
                    break;
                }
            }

            return new OwnTypeInfo(typeId, entry.Project, module);
        }

        private static INamedTypeSymbol Outermost(INamedTypeSymbol type)
        {
            INamedTypeSymbol current = type;
            while (current.ContainingType is { } outer)
            {
                current = outer;
            }

            return current;
        }

        private sealed record TypeIdInfo(string Id, string Project, string Namespace, bool IsAbstract);
    }

    private sealed record OwnTypeInfo(string TypeId, string Project, string? Module);
}
