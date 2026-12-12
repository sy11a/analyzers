using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

// LCOM4 per type (case 0004 R-030).
//
// For each class, struct and record (class or struct) declared in non-
// generated trees of non-test projects. Partial types are merged over all
// their parts: the symbol model returns one symbol regardless of how many
// parts declare the type, so the walk visits each part once and merges
// field accesses / method calls across parts.
//
// Nodes: methods and fields of this type.
//   Methods = ordinary (non-static, non-ctor, non-dtor, non-implicit)
//     instance methods, plus property/indexer/event accessors that have a
//     body. Constructors and members without a body are excluded (a
//     constructor touches every field through its initializer list and
//     would glue everything).
//   Fields = declared fields, plus auto-property backing fields. The
//     `IFieldSymbol.AssociatedSymbol` of a compiler-generated backing
//     field is the property symbol; `BuildPropertyToBackingField` walks
//     the type's fields and pairs each backing field with its property,
//     so an auto-property is just a property that has a backing field.
// Edges:
//   - method <-> field: the method reads or writes the field.
//   - method <-> method: the method calls another method of this type.
// LCOM4 = number of connected components that contain at least one method.
//   A field untouched by any method is an isolated component and does not
//   contribute (the brief: "a field touched by no method is not a
//   component"). A type with no method node has no LCOM4 (not reported).
//
// Walks use the semantic model (symbol lookup), not names. Member methods
// may live in multiple trees of the partial type; the model is taken from
// the compilation's GetSemanticModel for the tree each syntax reference
// lives in, so partial-type edge collection works across parts.
//
// `Compute(loaded, allowedProjectPaths, allowedTypeFullNames,
// cancellationToken)` accepts two optional whitelists — a set of
// project file paths and a set of type full names — applied before the
// sort and the top-20 cut, so an affected type ranked past the cut is
// still counted and shown. The project-path filter is applied
// project-side; the type-name filter is applied to the type results
// once produced, in the `ToDisplayString()` form the calculator
// reports. When either is null, the corresponding dimension is
// unfiltered. The `Compute(loaded, cancellationToken)` and
// `Compute(loaded, allowedProjectPaths, cancellationToken)` overloads
// keep the shape the full-mode build had before the `--affected` flag
// and the pack's touched-set filter (case 0005 P2 finding C).
//
// Output: types with LCOM4 > 1, sorted by LCOM4 desc then full name
// ordinal, the first 20, with a "N more" line when cut.
internal static class Lcom4Calculator
{
    private const int MaxReported = 20;

    internal sealed record TypeResult(string FullName, string ProjectPath, int Lcom4, int Methods, int Fields);

    internal sealed record Report(IReadOnlyList<TypeResult> Types, int CutOff, int Trimmed);

    public static Report Compute(LoadedSolution loaded, CancellationToken cancellationToken)
        => Compute(loaded, allowedProjectPaths: null, allowedTypeFullNames: null, cancellationToken);

    public static Report Compute(LoadedSolution loaded, IReadOnlySet<string>? allowedProjectPaths, CancellationToken cancellationToken)
        => Compute(loaded, allowedProjectPaths, allowedTypeFullNames: null, cancellationToken);

    public static Report Compute(
        LoadedSolution loaded,
        IReadOnlySet<string>? allowedProjectPaths,
        IReadOnlySet<string>? allowedTypeFullNames,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loaded);

        List<TypeResult> results = [];
        foreach (LoadedProject project in loaded.Projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (project.IsTestProject)
            {
                continue;
            }

            if (allowedProjectPaths is not null)
            {
                string normalized = ProcessHelpers.NormalizeFullPath(project.FilePath);
                if (!allowedProjectPaths.Contains(normalized))
                {
                    continue;
                }
            }

            results.AddRange(ComputeProject(loaded, project, cancellationToken));
        }

        if (allowedTypeFullNames is not null)
        {
            List<TypeResult> filtered = [];
            foreach (TypeResult result in results)
            {
                if (allowedTypeFullNames.Contains(result.FullName))
                {
                    filtered.Add(result);
                }
            }

            results = filtered;
        }

        results.Sort(static (a, b) =>
        {
            int byLcom4 = b.Lcom4.CompareTo(a.Lcom4);
            if (byLcom4 is not 0)
            {
                return byLcom4;
            }

            return string.CompareOrdinal(a.FullName, b.FullName);
        });

        (List<TypeResult> topTypes, int trimmed) = TopCut.Apply(results, MaxReported);

        return new Report(
            topTypes,
            CutOff: MaxReported,
            Trimmed: trimmed);
    }

    private static IEnumerable<TypeResult> ComputeProject(LoadedSolution loaded, LoadedProject project, CancellationToken cancellationToken)
    {
        Compilation compilation = project.Compilation;
        Project? roslynProject = loaded.Solution.GetProject(project.ProjectId);
        AnalyzerConfigOptionsProvider? provider = roslynProject?.AnalyzerOptions.AnalyzerConfigOptionsProvider;

        HashSet<INamedTypeSymbol> seen = [with(SymbolEqualityComparer.Default)];
        string projectPath = ProcessHelpers.NormalizeFullPath(project.FilePath);

        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (GeneratedCodeDetector.IsGenerated(tree, provider, cancellationToken))
            {
                continue;
            }

            SemanticModel model = compilation.GetSemanticModel(tree);
            SyntaxNode root = tree.GetRoot(cancellationToken);
            foreach (BaseTypeDeclarationSyntax typeDecl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(typeDecl, cancellationToken) is not INamedTypeSymbol type)
                {
                    continue;
                }

                if (!IsClassStructOrRecord(type))
                {
                    continue;
                }

                if (!seen.Add(type))
                {
                    continue;
                }

                TypeResult? result = ComputeFor(type, projectPath, compilation, cancellationToken);
                if (result?.Lcom4 > 1)
                {
                    yield return result;
                }
            }
        }
    }

    private static bool IsClassStructOrRecord(INamedTypeSymbol symbol)
    {
        // Records and record structs are class/struct under the hood; their
        // `IsRecord` covers both `record` and `record struct` declarations
        // (the `TypeKind` distinguishes them), so we accept any Class or
        // Struct whose `IsRecord` is true and any plain Class or Struct.
        // This handles all four shapes the brief lists.
        if (symbol.IsRecord)
        {
            return true;
        }

        return symbol.TypeKind is TypeKind.Class or TypeKind.Struct;
    }

    private static TypeResult? ComputeFor(INamedTypeSymbol type, string projectPath, Compilation compilation, CancellationToken cancellationToken)
    {
        List<IMethodSymbol> methodNodes = [];
        Dictionary<IMethodSymbol, int> methodIndex = [with(SymbolEqualityComparer.Default)];
        List<IFieldSymbol> fieldNodes = [];
        Dictionary<IFieldSymbol, int> fieldIndex = [with(SymbolEqualityComparer.Default)];
        Dictionary<IPropertySymbol, IFieldSymbol> propertyToBackingField = [with(SymbolEqualityComparer.Default)];

        CollectMembers(type, methodNodes, methodIndex, fieldNodes, fieldIndex, propertyToBackingField, cancellationToken);

        if (methodNodes.Count is 0)
        {
            return null;
        }

        UnionFind uf = new(methodNodes.Count + fieldNodes.Count);
        int fieldBase = methodNodes.Count;

        foreach (IMethodSymbol method in methodNodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectEdgesForMethod(method, type, compilation, methodIndex, fieldIndex, propertyToBackingField, fieldBase, uf, cancellationToken);
        }

        int components = uf.CountComponentsWithMethod(methodNodes.Count);
        return new TypeResult(
            FullName: type.ToDisplayString(),
            ProjectPath: projectPath,
            Lcom4: components,
            Methods: methodNodes.Count,
            Fields: fieldNodes.Count);
    }

    private static void CollectMembers(
        INamedTypeSymbol type,
        List<IMethodSymbol> methodNodes,
        Dictionary<IMethodSymbol, int> methodIndex,
        List<IFieldSymbol> fieldNodes,
        Dictionary<IFieldSymbol, int> fieldIndex,
        Dictionary<IPropertySymbol, IFieldSymbol> propertyToBackingField,
        CancellationToken cancellationToken)
    {
        BuildPropertyToBackingField(type, propertyToBackingField);
        foreach (ISymbol member in type.GetMembers())
        {
            ProcessMember(member, methodNodes, methodIndex, fieldNodes, fieldIndex, propertyToBackingField, cancellationToken);
        }
    }

    private static void BuildPropertyToBackingField(INamedTypeSymbol type, Dictionary<IPropertySymbol, IFieldSymbol> sink)
    {
        foreach (ISymbol member in type.GetMembers())
        {
            if (member is IFieldSymbol field
                && field.IsImplicitlyDeclared
                && field.AssociatedSymbol is IPropertySymbol property)
            {
                sink[property] = field;
            }
        }
    }

    private static void ProcessMember(
        ISymbol member,
        List<IMethodSymbol> methodNodes,
        Dictionary<IMethodSymbol, int> methodIndex,
        List<IFieldSymbol> fieldNodes,
        Dictionary<IFieldSymbol, int> fieldIndex,
        Dictionary<IPropertySymbol, IFieldSymbol> propertyToBackingField,
        CancellationToken cancellationToken)
    {
        // Only members declared in source count: skip `IsImplicitlyDeclared`
        // symbols (record-synthesised Equals/GetHashCode/PrintMembers/<Clone>$/
        // Deconstruct, the positional-record property accessors, the
        // EqualityContract property, ...) and members without
        // DeclaringSyntaxReferences. The property branch already drops auto-
        // properties to backing-field nodes, so the implicit accessors that
        // show up here never reach the method list.
        if (member.IsImplicitlyDeclared || member.DeclaringSyntaxReferences.Length is 0)
        {
            return;
        }

        // One branch per shape of member the LCOM4 walk sees. Members we
        // don't model (constructors, static constructors, finalizers) fall
        // through silently, which matches the pre-WIP behaviour.
        switch (member)
        {
            case IMethodSymbol { MethodKind: MethodKind.Ordinary } method:
                {
                    TryAddMethod(method, methodNodes, methodIndex);
                    break;
                }
            case IFieldSymbol field when !field.IsConst:
                {
                    TryAddField(field, fieldNodes, fieldIndex);
                    break;
                }
            case IPropertySymbol property:
                {
                    CollectPropertyMembers(property, methodNodes, methodIndex, fieldNodes, fieldIndex, propertyToBackingField, cancellationToken);
                    break;
                }
            case IEventSymbol @event:
                {
                    CollectEventMembers(@event, methodNodes, methodIndex, cancellationToken);
                    break;
                }
        }
    }

    private static void CollectPropertyMembers(
        IPropertySymbol property,
        List<IMethodSymbol> methodNodes,
        Dictionary<IMethodSymbol, int> methodIndex,
        List<IFieldSymbol> fieldNodes,
        Dictionary<IFieldSymbol, int> fieldIndex,
        Dictionary<IPropertySymbol, IFieldSymbol> propertyToBackingField,
        CancellationToken cancellationToken)
    {
        // An auto-property is recognised by its backing field. The map
        // built by `BuildPropertyToBackingField` walks every implicit
        // field on the type and pairs it with its associated property;
        // when one exists, the property is auto-implemented and the
        // backing field replaces the accessors as a node in the graph.
        // A property without a backing field falls through to the
        // accessors below (a `=>` expression body, a `get;`/`set;` with
        // either accessor customised, or an external / abstract / partial
        // property).
        if (propertyToBackingField.TryGetValue(property, out IFieldSymbol? backing))
        {
            TryAddField(backing, fieldNodes, fieldIndex);
            return;
        }

        TryAddAccessorIfHasBody(property.GetMethod, property, methodNodes, methodIndex, cancellationToken);
        TryAddAccessorIfHasBody(property.SetMethod, property, methodNodes, methodIndex, cancellationToken);
    }

    private static void CollectEventMembers(
        IEventSymbol @event,
        List<IMethodSymbol> methodNodes,
        Dictionary<IMethodSymbol, int> methodIndex,
        CancellationToken cancellationToken)
    {
        TryAddAccessorIfHasBody(@event.AddMethod, @event, methodNodes, methodIndex, cancellationToken);
        TryAddAccessorIfHasBody(@event.RemoveMethod, @event, methodNodes, methodIndex, cancellationToken);
        TryAddAccessorIfHasBody(@event.RaiseMethod, @event, methodNodes, methodIndex, cancellationToken);
    }

    private static void TryAddMethod(IMethodSymbol method, List<IMethodSymbol> sink, Dictionary<IMethodSymbol, int> index)
    {
        if (index.ContainsKey(method))
        {
            return;
        }

        _ = index.TryAdd(method, sink.Count);
        sink.Add(method);
    }

    private static void TryAddField(IFieldSymbol field, List<IFieldSymbol> sink, Dictionary<IFieldSymbol, int> index)
    {
        if (index.ContainsKey(field))
        {
            return;
        }

        _ = index.TryAdd(field, sink.Count);
        sink.Add(field);
    }

    private static void TryAddAccessorIfHasBody(IMethodSymbol? accessor, IPropertySymbol property, List<IMethodSymbol> methodNodes, Dictionary<IMethodSymbol, int> methodIndex, CancellationToken cancellationToken)
    {
        if (accessor?.IsImplicitlyDeclared is not false)
        {
            return;
        }

        if (!HasBody(accessor, property, cancellationToken))
        {
            return;
        }

        TryAddMethod(accessor, methodNodes, methodIndex);
    }

    private static void TryAddAccessorIfHasBody(IMethodSymbol? accessor, IEventSymbol @event, List<IMethodSymbol> methodNodes, Dictionary<IMethodSymbol, int> methodIndex, CancellationToken cancellationToken)
    {
        if (accessor?.IsImplicitlyDeclared is not false)
        {
            return;
        }

        if (!HasBody(accessor, @event, cancellationToken))
        {
            return;
        }

        TryAddMethod(accessor, methodNodes, methodIndex);
    }

    private static bool HasBody(IMethodSymbol accessor, IPropertySymbol _, CancellationToken cancellationToken)
    {
        if (accessor.DeclaringSyntaxReferences.Length is 0)
        {
            return false;
        }

        foreach (SyntaxReference sr in accessor.DeclaringSyntaxReferences)
        {
            if (PropertySyntaxHasBody(sr.GetSyntax(cancellationToken)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasBody(IMethodSymbol accessor, IEventSymbol _, CancellationToken cancellationToken)
    {
        if (accessor.DeclaringSyntaxReferences.Length is 0)
        {
            return false;
        }

        foreach (SyntaxReference sr in accessor.DeclaringSyntaxReferences)
        {
            SyntaxNode node = sr.GetSyntax(cancellationToken);
            if (node is AccessorDeclarationSyntax ad && (ad.Body is not null || ad.ExpressionBody is not null))
            {
                return true;
            }
        }

        return false;
    }

    private static bool PropertySyntaxHasBody(SyntaxNode node)
    {
        return node switch
        {
            AccessorDeclarationSyntax ad => ad.Body is not null || ad.ExpressionBody is not null,
            PropertyDeclarationSyntax pd => pd.ExpressionBody is not null,
            IndexerDeclarationSyntax idx => idx.ExpressionBody is not null,
            _ => false,
        };
    }

    private static void CollectEdgesForMethod(
        IMethodSymbol method,
        INamedTypeSymbol owner,
        Compilation compilation,
        Dictionary<IMethodSymbol, int> methodIndex,
        Dictionary<IFieldSymbol, int> fieldIndex,
        Dictionary<IPropertySymbol, IFieldSymbol> propertyToBackingField,
        int fieldBase,
        UnionFind uf,
        CancellationToken cancellationToken)
    {
        if (!methodIndex.TryGetValue(method, out int methodIdx))
        {
            return;
        }

        foreach (SyntaxReference sr in method.DeclaringSyntaxReferences)
        {
            SyntaxNode declaration = sr.GetSyntax(cancellationToken);
            SyntaxNode? body = FindExecutableBody(declaration);
            if (body is null)
            {
                continue;
            }

            SemanticModel model = compilation.GetSemanticModel(sr.SyntaxTree);
            // `DescendantNodesAndSelf` so the body root is visited: an
            // expression-bodied member like `int GetA() => a;` has the
            // identifier `a` as its body root (a leaf IdentifierNameSyntax),
            // which `DescendantNodes` skips and would yield no field edge.
            foreach (SyntaxNode node in body.DescendantNodesAndSelf())
            {
                cancellationToken.ThrowIfCancellationRequested();
                CollectFieldEdge(node, model, owner, methodIdx, fieldIndex, propertyToBackingField, fieldBase, uf, cancellationToken);
                CollectCallEdge(node, model, owner, methodIdx, methodIndex, uf, cancellationToken);
            }
        }
    }

    private static void CollectFieldEdge(
        SyntaxNode node,
        SemanticModel model,
        INamedTypeSymbol owner,
        int methodIdx,
        Dictionary<IFieldSymbol, int> fieldIndex,
        Dictionary<IPropertySymbol, IFieldSymbol> propertyToBackingField,
        int fieldBase,
        UnionFind uf,
        CancellationToken cancellationToken)
    {
        if (node is not IdentifierNameSyntax ident)
        {
            return;
        }

        ISymbol? symbol = model.GetSymbolInfo(ident, cancellationToken).Symbol;
        if (symbol is IFieldSymbol field
            && SymbolEqualityComparer.Default.Equals(field.ContainingType, owner)
            && fieldIndex.TryGetValue(field, out int fieldIdx))
        {
            uf.Union(methodIdx, fieldBase + fieldIdx);
        }
        else if (symbol is IPropertySymbol property
            && SymbolEqualityComparer.Default.Equals(property.ContainingType, owner)
            && propertyToBackingField.TryGetValue(property, out IFieldSymbol? backing)
            && fieldIndex.TryGetValue(backing, out int propFieldIdx))
        {
            // An auto-property is a field to the reader (the brief): reading or
            // writing the property joins the method to the property's backing-field
            // node.
            uf.Union(methodIdx, fieldBase + propFieldIdx);
        }
    }

    private static void CollectCallEdge(
        SyntaxNode node,
        SemanticModel model,
        INamedTypeSymbol owner,
        int methodIdx,
        Dictionary<IMethodSymbol, int> methodIndex,
        UnionFind uf,
        CancellationToken cancellationToken)
    {
        if (node is not InvocationExpressionSyntax invocation)
        {
            return;
        }

        ISymbol? symbol = model.GetSymbolInfo(invocation, cancellationToken).Symbol;
        if (symbol is not IMethodSymbol callee
            || !SymbolEqualityComparer.Default.Equals(callee.ContainingType, owner)
            || callee.IsImplicitlyDeclared
            || callee.MethodKind is not MethodKind.Ordinary
            || !methodIndex.TryGetValue(callee, out int calleeIdx))
        {
            return;
        }

        uf.Union(methodIdx, calleeIdx);
    }

    private static SyntaxNode? FindExecutableBody(SyntaxNode declaration)
    {
        return declaration switch
        {
            MethodDeclarationSyntax m => (SyntaxNode?)m.Body ?? m.ExpressionBody?.Expression,
            AccessorDeclarationSyntax a => (SyntaxNode?)a.Body ?? a.ExpressionBody?.Expression,
            _ => null,
        };
    }

    private sealed class UnionFind
    {
        private readonly int[] _parent;

        public UnionFind(int size)
        {
            _parent = new int[size];
            for (int i = 0; i < size; i++)
            {
                _parent[i] = i;
            }
        }

        public int Find(int x)
        {
            int root = x;
            while (_parent[root] != root)
            {
                root = _parent[root];
            }

            // Path compression on the way back.
            int current = x;
            while (_parent[current] != root)
            {
                int next = _parent[current];
                _parent[current] = root;
                current = next;
            }

            return root;
        }

        public void Union(int a, int b)
        {
            if (Find(a) == Find(b))
            {
                return;
            }

            _parent[Find(a)] = Find(b);
        }

        // Counts connected components that contain at least one method (any
        // node whose index is < methodCount). Field-only components are
        // excluded: a field never touched by a method is not an LCOM4
        // component (the brief).
        public int CountComponentsWithMethod(int methodCount)
        {
            HashSet<int> rootsWithMethod = [];
            for (int i = 0; i < _parent.Length; i++)
            {
                if (i >= methodCount)
                {
                    continue;
                }

                _ = rootsWithMethod.Add(Find(i));
            }

            return rootsWithMethod.Count;
        }
    }
}
