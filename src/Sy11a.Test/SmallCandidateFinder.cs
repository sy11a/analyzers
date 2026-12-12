using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sy11a.Gate;

namespace Sy11a.Test;

// The test classes of one Compilation that use no symbol from the small
// tier's banned list, counting their own helpers (R-086, R-022 cumulative).
// Pure: no file system, no processes. The class walk is semantic, but only
// over syntax the source actually names; production code the test calls is
// never scanned (BannedApiAnalyzers's contract — a banned call site is
// flagged by reading the call, not by walking the called method's body).
// The compilation is the one ProjectCompilations builds (T25b-2); the
// cancellation token drives the semantic-model calls. Only symbols the
// source names count, as with BannedApiAnalyzers; production code the test
// calls is never scanned.
internal static class SmallCandidateFinder
{
    private const string XunitFactAttributeName = "Xunit.FactAttribute";
    private const string XunitTheoryAttributeName = "Xunit.TheoryAttribute";

    // Looks up the assembly's own CSharpSyntaxTree for each syntax node
    // (the test classes are declared inside this compilation). The worklist
    // stays bounded: every symbol added to `visited` is checked once; the
    // walk is structural, not a graph search. The token is forwarded to the
    // semantic model; a small or zero test-class set is fine.
    public static SmallCandidateScan Scan(
        Compilation compilation,
        SmallTierBannedList banned,
        string repositoryRoot,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        ArgumentNullException.ThrowIfNull(banned);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        List<SmallCandidate> candidates = [];
        int testClassCount = 0;
        foreach (INamedTypeSymbol type in EnumerateAllTypes(compilation))
        {
            if (type.TypeKind is not TypeKind.Class || type.IsAbstract)
            {
                continue;
            }

            if (!HasDeclarationInRepository(type, compilation, repositoryRoot))
            {
                continue;
            }

            ClassCandidateWalk? walk = WalkClass(type, compilation, banned, repositoryRoot, ct);
            if (walk is null)
            {
                continue;
            }

            testClassCount++;
            if (walk.UsesBanned)
            {
                continue;
            }

            candidates.Add(new SmallCandidate(
                walk.ClassName,
                walk.Path,
                walk.Line,
                walk.TestCount));
        }

        candidates.Sort(static (a, b) => string.CompareOrdinal(a.ClassName, b.ClassName));
        return new SmallCandidateScan(testClassCount, candidates);
    }

    // Recurses through every namespace and type declaration in the
    // compilation. Each type is yielded once, even when partial: the symbol
    // model folds a partial class into one INamedTypeSymbol, regardless of
    // how many parts the source has. Nested types are reached through
    // GetTypeMembers(); a class under `namespace X;` is reached because
    // GetNamespaceMembers() returns `X` and the type is a member of it.
    private static IEnumerable<INamedTypeSymbol> EnumerateAllTypes(Compilation compilation) =>
        EnumerateFromNamespace(compilation.Assembly.GlobalNamespace);

    private static IEnumerable<INamedTypeSymbol> EnumerateFromNamespace(INamespaceSymbol ns)
    {
        foreach (INamespaceSymbol child in ns.GetNamespaceMembers())
        {
            foreach (INamedTypeSymbol nested in EnumerateFromNamespace(child))
            {
                yield return nested;
            }
        }

        foreach (INamedTypeSymbol type in ns.GetTypeMembers())
        {
            yield return type;
            foreach (INamedTypeSymbol nested in EnumerateNestedTypes(type))
            {
                yield return nested;
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> EnumerateNestedTypes(INamedTypeSymbol type)
    {
        foreach (INamedTypeSymbol nested in type.GetTypeMembers())
        {
            yield return nested;
            foreach (INamedTypeSymbol deeper in EnumerateNestedTypes(nested))
            {
                yield return deeper;
            }
        }
    }

    // The repository filter is applied here, not in the namespace walk: an
    // external base class (a referenced assembly's type) has no declaration
    // in this compilation, so it is excluded by construction; a generated
    // type that happens to live in a syntax tree of this compilation is
    // included if its syntax tree sits under the repository root.
    private static bool HasDeclarationInRepository(INamedTypeSymbol type, Compilation compilation, string repositoryRoot)
    {
        foreach (SyntaxReference reference in type.DeclaringSyntaxReferences)
        {
            if (!compilation.ContainsSyntaxTree(reference.SyntaxTree))
            {
                continue;
            }

            string absolute = reference.SyntaxTree.FilePath;
            if (string.IsNullOrEmpty(absolute) || !PathHelper.IsUnder(absolute, repositoryRoot))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    // Returns null when the class has no declaring syntax tree in this
    // compilation's repository slice, when no [Fact] / [Theory] method
    // shows up in the hierarchy, or when its helper walk found a banned
    // symbol. The "first declaration" is the one under the root with the
    // smallest (repo-relative path, line), compared ordinally, so a partial
    // class with parts in two files picks the smaller of the two; the line
    // is the line of the class identifier (`Identifier.GetLocation()`),
    // not the span start, so attribute lists do not pull the line up.
    private static ClassCandidateWalk? WalkClass(
        INamedTypeSymbol classSymbol,
        Compilation compilation,
        SmallTierBannedList banned,
        string repositoryRoot,
        CancellationToken ct)
    {
        (string path, int line)? firstDeclaration = null;
        foreach (SyntaxReference reference in classSymbol.DeclaringSyntaxReferences)
        {
            if (!compilation.ContainsSyntaxTree(reference.SyntaxTree))
            {
                continue;
            }

            string absolute = reference.SyntaxTree.FilePath;
            if (string.IsNullOrEmpty(absolute) || !PathHelper.IsUnder(absolute, repositoryRoot))
            {
                continue;
            }

            SyntaxNode node = reference.GetSyntax(ct);
            if (node is not BaseTypeDeclarationSyntax typeDecl)
            {
                continue;
            }

            string repoRelative = PathHelper.ToRepoRelative(absolute, repositoryRoot);
            int line = typeDecl.Identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            if (firstDeclaration is null
                || string.CompareOrdinal(repoRelative, firstDeclaration.Value.path) < 0
                || (string.CompareOrdinal(repoRelative, firstDeclaration.Value.path) is 0
                    && line < firstDeclaration.Value.line))
            {
                firstDeclaration = (repoRelative, line);
            }
        }

        if (firstDeclaration is null)
        {
            return null;
        }

        int testCount = CountTestMethods(classSymbol);
        if (testCount is 0)
        {
            return null;
        }

        bool usesBanned = ClassUsesBanned(classSymbol, compilation, banned, ct);
        return new ClassCandidateWalk(
            classSymbol.ToDisplayString(),
            firstDeclaration.Value.path,
            firstDeclaration.Value.line,
            testCount,
            usesBanned);
    }

    // Counts distinct [Fact] or [Theory] methods (including inherited)
    // along the `BaseType` chain, skipping a method when an already-counted
    // method overrides it. The walk goes from the most-derived class down
    // to the base, so an override of a [Fact] virtual M() is seen first and
    // the base M() is then shadowed by it. Distinctness is by method
    // symbol: a class that re-declares a base method with `[Fact]` is
    // counted once (a `new` declaration shadows the inherited method, but
    // Roslyn's `GetMembers()` returns the new one without a base link, so
    // the dedupe is by symbol identity).
    private static int CountTestMethods(INamedTypeSymbol classSymbol)
    {
        List<IMethodSymbol> counted = [];
        int count = 0;
        for (INamedTypeSymbol? current = classSymbol; current is not null; current = current.BaseType)
        {
            foreach (ISymbol member in current.GetMembers())
            {
                if (member is not IMethodSymbol method || method.MethodKind is not MethodKind.Ordinary)
                {
                    continue;
                }

                if (!HasTestAttribute(method))
                {
                    continue;
                }

                if (IsOverriddenByCounted(method, counted))
                {
                    continue;
                }

                count++;
                counted.Add(method);
            }
        }

        return count;
    }

    // Walks the OverriddenMethod chain of every already-counted method and
    // reports whether the candidate method sits on any of those chains. A
    // match means an already-counted derived method is shadowing this one;
    // the candidate is then skipped. The walk is O(d × c) where d is the
    // override depth (rarely > 2) and c is the count so far (small), so a
    // naive scan is fine.
    private static bool IsOverriddenByCounted(IMethodSymbol method, List<IMethodSymbol> counted)
    {
        foreach (IMethodSymbol existing in counted)
        {
            for (IMethodSymbol? over = existing.OverriddenMethod; over is not null; over = over.OverriddenMethod)
            {
                if (SymbolEqualityComparer.Default.Equals(over, method))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasTestAttribute(IMethodSymbol method)
    {
        foreach (AttributeData attribute in method.GetAttributes())
        {
            if (IsTestAttributeClass(attribute.AttributeClass))
            {
                return true;
            }
        }

        return false;
    }

    // Walks the attribute class and its base classes (the attribute class
    // is the most derived; the spec wants `Fact` and `Theory` to count
    // when the class or any of its base classes is `Xunit.FactAttribute` /
    // `Xunit.TheoryAttribute`, so an `Xunit.TheoryAttribute` derivative —
    // if anyone ever writes one — would still be picked up).
    private static bool IsTestAttributeClass(INamedTypeSymbol? attributeClass)
    {
        for (INamedTypeSymbol? current = attributeClass; current is not null; current = current.BaseType)
        {
            string display = current.OriginalDefinition.ToDisplayString();
            if (display is XunitFactAttributeName or XunitTheoryAttributeName)
            {
                return true;
            }
        }

        return false;
    }

    // Walks the class's own syntax (every DeclaringSyntaxReferences node)
    // and the syntax of every helper it references (methods, properties,
    // fields, events and named types it names, transitively, but only when
    // they are declared in this Compilation). A banned symbol anywhere in
    // that walk disqualifies the class. Stops the walk the moment a banned
    // symbol is found.
    //
    // Only symbols the source names count, as with BannedApiAnalyzers;
    // production code the test calls is never scanned (a banned call site
    // is detected by reading the call, not by walking the called method's
    // body).
    private static bool ClassUsesBanned(
        INamedTypeSymbol classSymbol,
        Compilation compilation,
        SmallTierBannedList banned,
        CancellationToken ct)
    {
        HashSet<ISymbol> visited = [with(SymbolEqualityComparer.Default)];
        Queue<SyntaxNode> worklist = [];

        // The class's own symbol is added to visited before the worklist is
        // seeded: a self-reference (a name that resolves back to the class)
        // must not re-scan the class, and every member of the class is
        // shadowed by the class body, which is already on the worklist.
        _ = visited.Add(classSymbol.OriginalDefinition);
        foreach (SyntaxReference reference in classSymbol.DeclaringSyntaxReferences)
        {
            if (compilation.ContainsSyntaxTree(reference.SyntaxTree))
            {
                worklist.Enqueue(reference.GetSyntax(ct));
            }
        }

        Dictionary<SyntaxTree, SemanticModel> models = [];
        SemanticModel GetModel(SyntaxTree tree)
        {
            if (!models.TryGetValue(tree, out SemanticModel? model))
            {
                model = compilation.GetSemanticModel(tree);
                models[tree] = model;
            }

            return model;
        }

        while (worklist.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            SyntaxNode current = worklist.Dequeue();
            foreach (SyntaxNode node in current.DescendantNodesAndSelf())
            {
                if (node is ExpressionSyntax or ConstructorInitializerSyntax or AttributeSyntax)
                {
                    SemanticModel model = GetModel(node.SyntaxTree);
                    SymbolInfo info = model.GetSymbolInfo(node, ct);
                    if (IsBannedSymbol(info.Symbol, banned, visited, compilation, worklist, ct))
                    {
                        return true;
                    }

                    foreach (ISymbol candidate in info.CandidateSymbols)
                    {
                        if (IsBannedSymbol(candidate, banned, visited, compilation, worklist, ct))
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    // True when the symbol is on the small-tier banned list. Otherwise
    // returns false; members and named types are enqueued exactly once
    // (kind-filtered) so their bodies are scanned too. Locals, parameters,
    // range variables, type parameters and namespaces are never followed:
    // a local has no body worth scanning, and a namespace's body is the
    // global namespace of a referenced assembly, not a source-level thing
    // the test names.
    private static bool IsBannedSymbol(
        ISymbol? symbol,
        SmallTierBannedList banned,
        HashSet<ISymbol> visited,
        Compilation compilation,
        Queue<SyntaxNode> worklist,
        CancellationToken ct)
    {
        if (symbol is null)
        {
            return false;
        }

        if (banned.IsBanned(symbol))
        {
            return true;
        }

        ISymbol start = (symbol as IMethodSymbol)?.ReducedFrom ?? symbol;
        ISymbol probe = start.OriginalDefinition;
        if (probe is not IMethodSymbol
            and not IPropertySymbol
            and not IFieldSymbol
            and not IEventSymbol
            and not INamedTypeSymbol)
        {
            return false;
        }

        if (!visited.Add(probe))
        {
            return false;
        }

        // A member whose containing type is already on the visited set has
        // its body inside a queued type declaration; enqueueing it again
        // would scan the same syntax a second time. The class itself was
        // added to visited before the worklist was seeded, so every member
        // of the class falls through this check and is never re-queued.
        if (probe.ContainingType is INamedTypeSymbol containing
            && visited.Contains(containing.OriginalDefinition))
        {
            return false;
        }

        EnqueueHelperDeclarations(probe, compilation, worklist, ct);
        return false;
    }

    // A helper's declaration is whatever its DeclaringSyntaxReferences
    // point at. For a method, property, event, indexer or constructor it is
    // the member declaration; for a field or a field-like event it is the
    // VariableDeclaratorSyntax (with its initializer); for a named type it
    // is the type declaration, one entry per partial part. The worklist
    // already checks whether the tree is in this compilation; this method
    // does the same and queues the node as it is, so no kind-specific
    // unwrapping is needed.
    private static void EnqueueHelperDeclarations(
        ISymbol symbol,
        Compilation compilation,
        Queue<SyntaxNode> worklist,
        CancellationToken ct)
    {
        foreach (SyntaxReference reference in symbol.DeclaringSyntaxReferences)
        {
            if (compilation.ContainsSyntaxTree(reference.SyntaxTree))
            {
                worklist.Enqueue(reference.GetSyntax(ct));
            }
        }
    }

    private sealed class ClassCandidateWalk
    {
        public ClassCandidateWalk(string className, string path, int line, int testCount, bool usesBanned)
        {
            ClassName = className;
            Path = path;
            Line = line;
            TestCount = testCount;
            UsesBanned = usesBanned;
        }

        public string ClassName { get; }

        public string Path { get; }

        public int Line { get; }

        public int TestCount { get; }

        public bool UsesBanned { get; }
    }
}
