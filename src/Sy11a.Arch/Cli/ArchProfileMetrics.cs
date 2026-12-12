using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;
using Sy11a.Metrics;

namespace Sy11a.Arch.Cli;

// The profile-mode metric no-growth judgement (case 0006 R-060 to R-063,
// R-012): for each changed `.cs` file that passed the compile-error
// check, every method-like declaration whose body the change touches
// (R-070-style line range via `ChangedLines.TouchesOrDeletesWithin`,
// deletions included) is judged against its base-ref value at the same
// documentation-comment ID. Head values come from `MetricEvaluator.ValuesOf`
// on `CodeMetricData.Compute`; base values come from the same evaluator
// over the base tree's swapped compilation. A symbol whose ID is not in
// the base tree is new, held to the threshold (R-061, S-6). The verdict
// gates cyclomatic complexity on method symbols (R-062) and reports MI,
// coupling, and depth of inheritance as nearby notes (R-063).
//
// `boundary` is the repository boundary of the run, as
// `RepositoryBoundaryScope.Of` creates it: the depth of
// inheritance stops at the first base from outside the repository, the
// same rule the analyzer applies.
internal static class ArchProfileMetrics
{
    // One method-like declaration whose body the change touches: the
    // symbol (a method or a property/indexer getter) and the Location of
    // its declaration token (the identifier, the accessor keyword, the
    // operator token, the `this` keyword on an indexer, ...). The
    // location is the one AddFinding reports, so the finding points at
    // the change line in headTree even when the symbol's first source
    // location is in another file (a partial method or partial type).
    private sealed record TouchedMember(ISymbol Symbol, Location Location);

    // The touched walk's output: the method-like declarations and the
    // types the change touched by transitivity (the nearest containing
    // type of every touched member, deduplicated).
    private sealed record TouchedWalk(IReadOnlyList<TouchedMember> Members, IReadOnlyList<INamedTypeSymbol> Types);

    public static async Task JudgeAsync(
        string normalisedPath,
        SyntaxTree headTree,
        SemanticModel headModel,
        IBaseTreeSource baseSource,
        WorkingTreeChange change,
        List<ProfileFinding> failing,
        List<ProfileFinding> nearby,
        RepositoryBoundaryScope boundary,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        TouchedWalk touched = CollectTouched(headTree, headModel, normalisedPath, change, ct);
        if (touched.Members.Count is 0)
        {
            // No touched symbols: the base is not read (R-061).
            return;
        }

        MetricsContext headContext = new(
            headModel.Compilation,
            ct,
            isOutsideRepository: boundary.IsOutside(headModel.Compilation));
        BaseLoader baseLoader = new(baseSource, ct);

        // Judge every touched method-like symbol. Each value is its own
        // verdict; a single method can produce several findings (a gating
        // SYA0101 or SYA0107 for complexity and report-only SYA0102 to
        // SYA0104 for MI, coupling, depth).
        foreach (TouchedMember member in touched.Members)
        {
            ct.ThrowIfCancellationRequested();
            ImmutableArray<MetricValue> headValues = MetricEvaluator.ValuesOf(CodeMetricData.Compute(member.Symbol, headContext));
            await JudgeMemberAsync(
                normalisedPath,
                member.Symbol,
                member.Location,
                headValues,
                baseLoader,
                change,
                failing,
                nearby,
                boundary,
                ct).ConfigureAwait(false);
        }

        // A touched type (R-012): the rule is symbol-wide, so the
        // nearest containing type of every touched member gets its own
        // metric values judged. The type itself is touched only by
        // transitivity; the location is the type's declaration in
        // headTree, not the member's.
        Dictionary<string, ISymbol>? baseMap = await baseLoader.GetBaseMapAsync().ConfigureAwait(false);
        foreach (INamedTypeSymbol type in touched.Types)
        {
            ct.ThrowIfCancellationRequested();
            ImmutableArray<MetricValue> headValues = MetricEvaluator.ValuesOf(CodeMetricData.Compute(type, headContext));
            JudgeTypeValues(normalisedPath, type, headTree, headValues, baseMap, baseLoader.BaseCompilation, change, failing, nearby, boundary, ct);
        }
    }

    // Walks `headTree`'s method-like declarations and collects the ones
    // whose span the change touches. `touchedTypes` collects the nearest
    // `ContainingType` of every touched member (deduplicated), so the
    // same change does not produce duplicate type findings for nested
    // types.
    private static TouchedWalk CollectTouched(
        SyntaxTree headTree,
        SemanticModel headModel,
        string normalisedPath,
        WorkingTreeChange change,
        CancellationToken ct)
    {
        List<TouchedMember> members = [];
        HashSet<INamedTypeSymbol> types = [with(SymbolEqualityComparer.Default)];

        CompilationUnitSyntax root = headTree.GetCompilationUnitRoot(ct);
        foreach (SyntaxNode node in root.DescendantNodes(static n => n is not (BlockSyntax or ArrowExpressionClauseSyntax)))
        {
            ct.ThrowIfCancellationRequested();
            IMethodSymbol? symbol = GetMethodLikeSymbol(node, headModel, ct);
            if (symbol is null)
            {
                continue;
            }

            if (!IsMemberSpanTouched(node, normalisedPath, change))
            {
                continue;
            }

            AppendTouched(symbol, DeclarationLocationOf(node), members, types);
        }

        return new TouchedWalk(members, [.. types]);
    }

    // Returns the method-like symbol to judge for the given syntax node:
    // methods directly, accessors directly, and the getter for
    // expression-bodied properties and indexers. A property / indexer
    // without an expression body contributes no symbol here (its
    // accessors, if any, are handled when they are walked as
    // AccessorDeclarationSyntax). Other node kinds return null. The same
    // helper is used on the head side (to collect touched method-like
    // symbols) and on the base side (to populate the doc-comment ID ->
    // symbol map); the base map still adds named types separately.
    private static IMethodSymbol? GetMethodLikeSymbol(SyntaxNode node, SemanticModel model, CancellationToken ct)
    {
        return node switch
        {
            BaseMethodDeclarationSyntax method => model.GetDeclaredSymbol(method, ct),
            AccessorDeclarationSyntax accessor => model.GetDeclaredSymbol(accessor, ct),
            PropertyDeclarationSyntax property when property.ExpressionBody is not null
                => model.GetDeclaredSymbol(property, ct)?.GetMethod,
            IndexerDeclarationSyntax indexer when indexer.ExpressionBody is not null
                => model.GetDeclaredSymbol(indexer, ct)?.GetMethod,
            _ => null,
        };
    }

    // A method-like declaration's whole-declaration span: 1-based start
    // and end lines (inclusive). The change touching any line in the span
    // counts (deletions included). A whole new file touches every symbol
    // in it (ChangedLines.TouchesOrDeletesWithin already says true).
    private static bool IsMemberSpanTouched(SyntaxNode node, string normalisedPath, WorkingTreeChange change)
    {
        FileLinePositionSpan span = node.GetLocation().GetLineSpan();
        int start = span.StartLinePosition.Line + 1;
        int end = span.EndLinePosition.Line + 1;
        return change.Lines.TouchesOrDeletesWithin(normalisedPath, start, end);
    }

    // The declaration token's Location for one method-like node: the
    // identifier for methods, the accessor keyword for accessors, the
    // operator token for operators, the indexer's `this` keyword for
    // expression-bodied indexers, and the property identifier for
    // expression-bodied properties. Falls back to the node's own span
    // when no token matches.
    private static Location DeclarationLocationOf(SyntaxNode node)
    {
        return node switch
        {
            AccessorDeclarationSyntax accessor => accessor.Keyword.GetLocation(),
            MethodDeclarationSyntax m => m.Identifier.GetLocation(),
            ConstructorDeclarationSyntax c => c.Identifier.GetLocation(),
            DestructorDeclarationSyntax d => d.Identifier.GetLocation(),
            ConversionOperatorDeclarationSyntax co => co.Type.GetLocation(),
            OperatorDeclarationSyntax op => op.OperatorToken.GetLocation(),
            PropertyDeclarationSyntax p when p.ExpressionBody is not null => p.Identifier.GetLocation(),
            IndexerDeclarationSyntax i when i.ExpressionBody is not null => i.ThisKeyword.GetLocation(),
            _ => node.GetLocation(),
        };
    }

    // Append a touched method-like symbol, skipping one without a doc ID.
    // A symbol without a documentation comment ID cannot be matched with
    // the base, so it is skipped (method-like symbols in source always
    // have one in practice).
    private static void AppendTouched(
        ISymbol symbol,
        Location location,
        List<TouchedMember> members,
        HashSet<INamedTypeSymbol> types)
    {
        string? documentationId = symbol.GetDocumentationCommentId();
        if (string.IsNullOrEmpty(documentationId))
        {
            return;
        }

        members.Add(new TouchedMember(symbol, location));
        if (symbol.ContainingType is not { } containing)
        {
            return;
        }

        _ = types.Add(containing);
    }

    // Walks the base tree's method-like declarations and named-type
    // declarations, building a doc-comment ID -> symbol map. The semantic
    // model's binding is best-effort: errors in the base compilation do
    // not stop this (R-061). The method-like branch uses the same helper
    // as the head side, so an expression-bodied property / indexer on
    // the head side (which judges the getter) lines up with the base
    // map's getter entry, and a property / indexer without an
    // expression body contributes nothing (its accessors, if any, are
    // added through `AccessorDeclarationSyntax`).
    private static Dictionary<string, ISymbol> BuildBaseSymbolMap(SyntaxTree baseTree, SemanticModel baseModel, CancellationToken ct)
    {
        Dictionary<string, ISymbol> map = [with(StringComparer.Ordinal)];
        CompilationUnitSyntax root = baseTree.GetCompilationUnitRoot(ct);
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            ct.ThrowIfCancellationRequested();
            ISymbol? symbol = GetMethodLikeSymbol(node, baseModel, ct);
            if (symbol is null && node is BaseTypeDeclarationSyntax typeDecl)
            {
                symbol = baseModel.GetDeclaredSymbol(typeDecl, ct);
            }

            if (symbol is null)
            {
                continue;
            }

            string? documentationId = symbol.GetDocumentationCommentId();
            if (string.IsNullOrEmpty(documentationId))
            {
                continue;
            }

            _ = map.TryAdd(documentationId, symbol);
        }

        return map;
    }

    // Applies the verdict table for one method-like symbol's head values.
    // Async because the base map may need to be loaded on the first call.
    private static async Task JudgeMemberAsync(
        string normalisedPath,
        ISymbol headSymbol,
        Location headLocation,
        ImmutableArray<MetricValue> headValues,
        BaseLoader baseLoader,
        WorkingTreeChange change,
        List<ProfileFinding> failing,
        List<ProfileFinding> nearby,
        RepositoryBoundaryScope boundary,
        CancellationToken ct)
    {
        Dictionary<string, ISymbol>? baseMap = await baseLoader.GetBaseMapAsync().ConfigureAwait(false);
        Dictionary<string, MetricValue>? baseValues = BaseValuesFor(headSymbol, baseMap, baseLoader.BaseCompilation, boundary, ct);
        JudgeValues(normalisedPath, headSymbol, headLocation, headValues, baseValues, change, failing, nearby);
    }

    // A type's base value comes from the same doc-comment ID map; the
    // head value carries the key directly. The location is the type's
    // declaration in headTree (the type contains a touched member
    // declared in headTree, so a location there always exists; the
    // fallback handles the rare case it does not).
    private static void JudgeTypeValues(
        string normalisedPath,
        INamedTypeSymbol headType,
        SyntaxTree headTree,
        ImmutableArray<MetricValue> headValues,
        Dictionary<string, ISymbol>? baseMap,
        Compilation? baseCompilation,
        WorkingTreeChange change,
        List<ProfileFinding> failing,
        List<ProfileFinding> nearby,
        RepositoryBoundaryScope boundary,
        CancellationToken ct)
    {
        Location location = LocationOfTypeIn(headType, headTree, ct);
        Dictionary<string, MetricValue>? baseValues = BaseValuesFor(headType, baseMap, baseCompilation, boundary, ct);
        JudgeValues(normalisedPath, headType, location, headValues, baseValues, change, failing, nearby);
    }

    // The shared verdict loop: for every head value, look up the base
    // value with the same rule key and judge the pair. A missing base
    // value (a new symbol, R-061) holds the head value to the threshold.
    private static void JudgeValues(
        string normalisedPath,
        ISymbol headSymbol,
        Location headLocation,
        ImmutableArray<MetricValue> headValues,
        Dictionary<string, MetricValue>? baseValues,
        WorkingTreeChange change,
        List<ProfileFinding> failing,
        List<ProfileFinding> nearby)
    {
        foreach (MetricValue head in headValues)
        {
            MetricValue? baseValue = Lookup(baseValues, head.Key);
            JudgeValue(normalisedPath, headSymbol, headLocation, head, baseValue, change.BaseRef, failing, nearby);
        }
    }

    private static Location LocationOfTypeIn(INamedTypeSymbol type, SyntaxTree headTree, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (Location candidate in type.Locations)
        {
            if (candidate.SourceTree is { } tree && tree.Equals(headTree))
            {
                return candidate;
            }
        }

        return headTree.GetRoot(ct).GetLocation();
    }

    // The base MetricValues keyed by their rule key for one head symbol.
    // Returns null when the symbol is new (not in the base map or the
    // base compilation was not loaded). Each base value's Key is the
    // rule key, so two keys never collide inside one base.
    private static Dictionary<string, MetricValue>? BaseValuesFor(
        ISymbol headSymbol,
        Dictionary<string, ISymbol>? baseMap,
        Compilation? baseCompilation,
        RepositoryBoundaryScope boundary,
        CancellationToken ct)
    {
        if (baseMap is null || baseCompilation is null)
        {
            return null;
        }

        string? documentationId = headSymbol.GetDocumentationCommentId();
        if (string.IsNullOrEmpty(documentationId))
        {
            return null;
        }

        if (!baseMap.TryGetValue(documentationId, out ISymbol? baseSymbol))
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();
        MetricsContext baseContext = new(
            baseCompilation,
            ct,
            isOutsideRepository: boundary.IsOutside(baseCompilation));
        ImmutableArray<MetricValue> baseValues = MetricEvaluator.ValuesOf(CodeMetricData.Compute(baseSymbol, baseContext));
        Dictionary<string, MetricValue> byKey = [with(StringComparer.Ordinal)];
        foreach (MetricValue b in baseValues)
        {
            byKey[b.Key] = b;
        }

        return byKey;
    }

    private static MetricValue? Lookup(Dictionary<string, MetricValue>? map, string key)
        => map?.TryGetValue(key, out MetricValue? value) is true ? value : null;

    // The verdict table (R-060, R-062, R-063). Per head MetricValue, with
    // the base value (same Key, if any):
    //   - head not over the threshold: nothing.
    //   - head over, base missing OR base not over: gating -> SYA0101 to
    //     failing; report-only -> SYA0102/3/4 to nearby.
    //   - head over, base over, head.IsWorseThan(base): gating -> SYA0107
    //     to failing; report-only -> its ID to nearby.
    //   - head over, base over, not worse: nothing.
    private static void JudgeValue(
        string normalisedPath,
        ISymbol headSymbol,
        Location headLocation,
        MetricValue head,
        MetricValue? baseValue,
        string baseRef,
        List<ProfileFinding> failing,
        List<ProfileFinding> nearby)
    {
        if (!head.IsOverThreshold)
        {
            return;
        }

        bool isGating = IsGating(head.Key, headSymbol);
        bool baseOverOrMissing = baseValue?.IsOverThreshold is not true;
        if (baseOverOrMissing)
        {
            string ruleId = isGating ? "SYA0101" : RuleIdForKey(head.Key);
            string level = isGating ? "error" : "warning";
            string message = MetricMessages.FormatOverThreshold(head.Key, headSymbol.ToDisplayString(), head.Value, head.Threshold);
            AddFinding(ruleId, level, message, normalisedPath, headLocation, isGating ? failing : nearby);
            return;
        }

        if (head.IsWorseThan(baseValue!))
        {
            string ruleId = isGating ? "SYA0107" : RuleIdForKey(head.Key);
            string level = isGating ? "error" : "warning";
            string message = isGating
                ? MetricMessages.FormatWorseThanBaseline(headSymbol.ToDisplayString(), head.Value, baseValue!.Value, baseRef, head.Threshold)
                : MetricMessages.FormatReportOnlyWorseThanBaseline(headSymbol.ToDisplayString(), MetricMessages.WordsFor(head.Key), head.Value, baseValue!.Value, baseRef, head.Threshold);
            AddFinding(ruleId, level, message, normalisedPath, headLocation, isGating ? failing : nearby);
        }
    }

    // Gating = cyclomatic_complexity on a method symbol (R-062). MI,
    // coupling, and depth of inheritance are report-only.
    private static bool IsGating(string key, ISymbol symbol)
        => key is "cyclomatic_complexity" && symbol is IMethodSymbol;

    private static string RuleIdForKey(string key)
    {
        return key switch
        {
            "maintainability_index" => "SYA0102",
            "class_coupling" => "SYA0103",
            _ => "SYA0104",
        };
    }

    private static void AddFinding(
        string ruleId,
        string level,
        string message,
        string normalisedPath,
        Location location,
        List<ProfileFinding> sink)
    {
        LinePosition position = location.GetLineSpan().StartLinePosition;
        sink.Add(new ProfileFinding(
            RuleId: ruleId,
            Level: level,
            Message: message,
            Path: normalisedPath,
            StartLine: position.Line + 1,
            StartColumn: position.Character + 1,
            EndLine: position.Line + 1,
            EndColumn: position.Character + 1));
    }

    // The base is loaded at most once per file (R-061, R-012). The first
    // call to `GetBaseMapAsync` invokes the supplied source; subsequent
    // calls return the cached base compilation, the doc-comment ID map,
    // and the loaded base (null for a new file).
    private sealed class BaseLoader
    {
        private readonly IBaseTreeSource _baseSource;
        private readonly CancellationToken _ct;
        private (SyntaxTree Tree, SemanticModel Model)? _baseLoaded;
        private Dictionary<string, ISymbol>? _baseSymbolMap;
        private bool _attempted;

        public BaseLoader(IBaseTreeSource baseSource, CancellationToken ct)
        {
            _baseSource = baseSource;
            _ct = ct;
        }

        public Compilation? BaseCompilation { get; private set; }

        public async Task<Dictionary<string, ISymbol>?> GetBaseMapAsync()
        {
            if (!_attempted)
            {
                _baseLoaded = await _baseSource.LoadAsync(_ct).ConfigureAwait(false);
                _attempted = true;
                if (_baseLoaded is { } loaded)
                {
                    BaseCompilation = loaded.Model.Compilation;
                    _baseSymbolMap = BuildBaseSymbolMap(loaded.Tree, loaded.Model, _ct);
                }
            }

            return _baseSymbolMap;
        }
    }
}
