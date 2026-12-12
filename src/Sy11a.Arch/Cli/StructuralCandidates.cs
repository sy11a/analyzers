using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// The structural candidates of D21 (spec R-042): for each type declared or changed in changed
// lines, the other types of the solution with the same base type (other than `object`) or at
// least one shared interface, whose member-name Jaccard similarity is >= the policy
// threshold. The list is advisory text for the Opus review prompt and never a finding.
//
// The candidates only look at non-generated trees of non-test projects: the analyzer walks the
// same way for its own gates. Member names are the simple type-name strings of methods,
// properties, fields and events; constructors, operators, indexers are out (they share the
// type's name and would inflate every score to 1).
internal static class StructuralCandidates
{
    public static IReadOnlyList<StructuralCandidate> Compute(
        LoadedSolution loaded,
        ChangedLines changedLines,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(changedLines);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        TypeIndex index = TypeIndex.Build(loaded, cancellationToken);
        HashSet<string> rootTypeIds = CollectRootTypeIds(changedLines, repositoryRoot, index);
        return ComputeForRootTypeIds(rootTypeIds, index, repositoryRoot);
    }

    // Overload used by the pack's Reuse section (case 0005 P3): the root type ids
    // come from `TouchedSet.TouchedSymbolIds` (T: ids), not from a `ChangedLines`.
    // Same scoring path, same sort, same threshold; the existing check overload
    // funnels through here.
    public static IReadOnlyList<StructuralCandidate> ComputeForRootTypeIds(
        LoadedSolution loaded,
        IReadOnlyCollection<string> rootTypeIds,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(rootTypeIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        TypeIndex index = TypeIndex.Build(loaded, cancellationToken);
        HashSet<string> ids = FilterKnownTypeIds(rootTypeIds, index);
        return ComputeForRootTypeIds(ids, index, repositoryRoot);
    }

    private static IReadOnlyList<StructuralCandidate> ComputeForRootTypeIds(
        HashSet<string> rootTypeIds,
        TypeIndex index,
        string repositoryRoot)
    {
        if (rootTypeIds.Count is 0)
        {
            return [];
        }

        return BuildCandidates(rootTypeIds, index, repositoryRoot);
    }

    // A linked file or a multi-target project can list the same type
    // twice in the index: the inner loop's `other.TypeId == root.TypeId`
    // check skips those pairs, but the (root, other) line still appears
    // once per duplicate. Collapsing by id keeps one record per type so
    // the pairing is unique; the first occurrence is kept so the
    // `j < i` check still picks the same `Other` for a given pair and
    // `check --affected`'s output does not shift.
    private static TypeRecord[] DedupeByTypeId(IReadOnlyList<TypeRecord> records)
    {
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        List<TypeRecord> ordered = [];
        foreach (TypeRecord record in records)
        {
            if (seen.Add(record.TypeId))
            {
                ordered.Add(record);
            }
        }

        return [.. ordered];
    }

    // Drop ids the index never saw: a touched symbol that is not a type the
    // structural walk recognises (e.g. a member) cannot be a root in D21 and is
    // silently skipped, matching the `TouchedSymbolIds` predicate the section
    // builder already keeps.
    private static HashSet<string> FilterKnownTypeIds(IReadOnlyCollection<string> ids, TypeIndex index)
    {
        HashSet<string> result = [with(StringComparer.Ordinal)];
        foreach (string id in ids)
        {
            if (index.TryGet(id, out _))
            {
                _ = result.Add(id);
            }
        }

        return result;
    }

    // Each root is compared with every other type: a match only depends on the
    // base-type / interface overlap, not on a sort order, so restricting the
    // inner loop to `j > i` would drop every pair where the non-root side sorts
    // before the touched type. The pair is skipped only when both sides share a
    // doc id or both sides are roots and the other sits before this one in the
    // index (each unordered root pair must appear once, with the root that
    // comes first in the index on the root side: that keeps `check
    // --affected`'s existing root-root lines stable and still widens the list
    // with the pairs the previous loop missed). A (root, non-root) pair is
    // always emitted, with the root on the root side so the reuse section's
    // name and line stay stable.
    private static IReadOnlyList<StructuralCandidate> BuildCandidates(HashSet<string> rootTypeIds, TypeIndex index, string repositoryRoot)
    {
        List<StructuralCandidate> result = [];
        TypeRecord[] ordered = DedupeByTypeId(index.All);
        for (int i = 0; i < ordered.Length; i++)
        {
            TypeRecord root = ordered[i];
            if (!rootTypeIds.Contains(root.TypeId))
            {
                continue;
            }

            for (int j = 0; j < ordered.Length; j++)
            {
                if (j == i)
                {
                    continue;
                }

                TypeRecord other = ordered[j];
                if (other.TypeId == root.TypeId)
                {
                    continue;
                }

                if (rootTypeIds.Contains(other.TypeId) && j < i)
                {
                    continue;
                }

                if (!SharesBaseTypeOrInterface(root, other))
                {
                    continue;
                }

                double score = Jaccard(root.MemberNames, other.MemberNames);
                if (score < JscpdPolicy.StructuralSimilarityThreshold)
                {
                    continue;
                }

                result.Add(new StructuralCandidate(
                    root.TypeId,
                    PathHelper.MakeRepoRelative(root.Path, repositoryRoot),
                    root.DisplayName,
                    other.TypeId,
                    PathHelper.MakeRepoRelative(other.Path, repositoryRoot),
                    other.DisplayName,
                    score));
            }
        }

        return [.. result
            .OrderByDescending(static c => c.Score)
            .ThenBy(static c => c.RootRelative, StringComparer.Ordinal)
            .ThenBy(static c => c.OtherRelative, StringComparer.Ordinal),];
    }

    // A type is "in changed lines" when any part's declaration line or any member line in
    // that part's file is in a changed range of that same file. Each partial declaration has
    // its own tree, path and line numbers (R-042 / D21).
    private static HashSet<string> CollectRootTypeIds(ChangedLines changedLines, string repositoryRoot, TypeIndex index)
    {
        HashSet<string> ids = [with(StringComparer.Ordinal)];
        foreach (TypeRecord record in index.All)
        {
            if (TypeTouchesChanges(record, repositoryRoot, changedLines))
            {
                _ = ids.Add(record.TypeId);
            }
        }

        return ids;
    }

    private static bool TypeTouchesChanges(TypeRecord record, string repositoryRoot, ChangedLines changedLines)
    {
        foreach (TypePart part in record.Parts)
        {
            string partPath = PathHelper.MakeRepoRelative(part.Path, repositoryRoot);
            if (!changedLines.Files.TryGetValue(partPath, out ChangedFileLines? lines))
            {
                continue;
            }

            if (lines.WholeFile)
            {
                return true;
            }

            if (PartLineTouches(part.DeclarationLine, lines))
            {
                return true;
            }

            foreach (int line in part.MemberLines)
            {
                if (PartLineTouches(line, lines))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool PartLineTouches(int line, ChangedFileLines lines)
    {
        foreach (ChangedLineRange range in lines.Ranges)
        {
            if (range.StartLine <= line && line <= range.EndLine)
            {
                return true;
            }
        }

        return false;
    }

    // "Same base type (other than `object`) or at least one shared interface" — the brief's
    // criterion. The base type's documentation id is what we compare (an `object` base is the
    // Roslyn default for a class without `:` and never carries useful similarity signal).
    // An interface match is on the documentation id set.
    private static bool SharesBaseTypeOrInterface(TypeRecord left, TypeRecord right)
    {
        bool sameBaseType = left.BaseTypeId is { } baseId
            && !baseId.Equals("T:System.Object", StringComparison.Ordinal)
            && string.Equals(baseId, right.BaseTypeId, StringComparison.Ordinal);
        bool sharedInterface = left.InterfaceIds.Any(id => right.InterfaceIds.Contains(id));
        return sameBaseType || sharedInterface;
    }

    private static double Jaccard(HashSet<string> left, HashSet<string> right)
    {
        if (left.Count is 0 && right.Count is 0)
        {
            return 0.0;
        }

        HashSet<string> intersection = new(left, StringComparer.Ordinal);
        intersection.IntersectWith(right);
        HashSet<string> union = new(left, StringComparer.Ordinal);
        union.UnionWith(right);
        return (double)intersection.Count / union.Count;
    }

    // The solution-wide type index, built once per run: one record per type symbol
    // (`SymbolEqualityComparer.Default`) across all its partial declarations. A partial type
    // has multiple parts, each with its own tree, path, declaration line and member lines;
    // the type's `MemberNames` / `InterfaceIds` / `BaseTypeId` cover the whole symbol so the
    // similarity walk sees every member of every part. `Path` is the first part's path and
    // is only used to display the candidate.
    private sealed class TypeIndex
    {
        private readonly Dictionary<string, TypeRecord> _byId = [with(StringComparer.Ordinal)];

        private TypeIndex(List<TypeRecord> records) => All = records;

        public IReadOnlyList<TypeRecord> All { get; }

        public bool TryGet(string typeId, out TypeRecord? record) => _byId.TryGetValue(typeId, out record);

        public static TypeIndex Build(LoadedSolution loaded, CancellationToken cancellationToken)
        {
            Dictionary<INamedTypeSymbol, TypeRecord> records = [with(SymbolEqualityComparer.Default)];
            foreach (LoadedProject project in loaded.Projects)
            {
                if (project.IsTestProject)
                {
                    continue;
                }

                IndexProject(project, loaded, records, cancellationToken);
            }

            TypeIndex index = new([.. records.Values]);
            foreach (TypeRecord record in index.All)
            {
                _ = index._byId.TryAdd(record.TypeId, record);
            }

            return index;
        }

        private static void IndexProject(
            LoadedProject project,
            LoadedSolution loaded,
            Dictionary<INamedTypeSymbol, TypeRecord> records,
            CancellationToken cancellationToken)
            => ProjectTreeWalker.ForEachNonGeneratedTree(project, loaded, (tree, model) => IndexTree(tree, model, records, cancellationToken), cancellationToken);

        private static void IndexTree(
            SyntaxTree tree,
            SemanticModel model,
            Dictionary<INamedTypeSymbol, TypeRecord> records,
            CancellationToken cancellationToken)
        {
            SyntaxNode root = tree.GetRoot(cancellationToken);
            foreach (BaseTypeDeclarationSyntax typeDecl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(typeDecl, cancellationToken) is not INamedTypeSymbol named)
                {
                    continue;
                }

                string? id = named.GetDocumentationCommentId();
                if (string.IsNullOrEmpty(id))
                {
                    continue;
                }

                IndexPart(named, id, tree, typeDecl, records, cancellationToken);
            }
        }

        private static void IndexPart(
            INamedTypeSymbol named,
            string id,
            SyntaxTree tree,
            BaseTypeDeclarationSyntax typeDecl,
            Dictionary<INamedTypeSymbol, TypeRecord> records,
            CancellationToken cancellationToken)
        {
            TypePart part = CreatePart(named, tree, typeDecl, cancellationToken);
            if (records.TryGetValue(named, out TypeRecord? record))
            {
                record.Parts.Add(part);
                return;
            }

            record = CreateRecord(named, id) with { Path = tree.FilePath };
            records.Add(named, record);
            record.Parts.Add(part);
        }

        private static TypeRecord CreateRecord(INamedTypeSymbol named, string id)
        {
            HashSet<string> memberNames = [with(StringComparer.Ordinal)];
            foreach (ISymbol member in named.GetMembers())
            {
                if (IsSkippableMember(member))
                {
                    continue;
                }

                _ = memberNames.Add(member.Name);
            }

            HashSet<string> interfaceIds = [with(StringComparer.Ordinal)];
            foreach (INamedTypeSymbol iface in named.AllInterfaces)
            {
                string? iid = iface.GetDocumentationCommentId();
                if (!string.IsNullOrEmpty(iid))
                {
                    _ = interfaceIds.Add(iid);
                }
            }

            string? baseTypeId = null;
            INamedTypeSymbol? baseType = named.BaseType;
            if (baseType is not null && baseType.SpecialType is not SpecialType.System_Object)
            {
                string? bid = baseType.GetDocumentationCommentId();
                if (!string.IsNullOrEmpty(bid))
                {
                    baseTypeId = bid;
                }
            }

            return new TypeRecord(
                TypeId: id,
                DisplayName: named.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                Path: string.Empty,
                MemberNames: memberNames,
                InterfaceIds: interfaceIds,
                BaseTypeId: baseTypeId,
                Parts: []);
        }

        private static TypePart CreatePart(INamedTypeSymbol named, SyntaxTree tree, BaseTypeDeclarationSyntax typeDecl, CancellationToken cancellationToken)
        {
            int declarationLine = tree.GetLineSpan(typeDecl.Span, cancellationToken).StartLinePosition.Line + 1;
            List<int> memberLines = [];

            foreach (ISymbol member in named.GetMembers())
            {
                if (IsSkippableMember(member))
                {
                    continue;
                }

                if (member.DeclaringSyntaxReferences.Length is 0)
                {
                    continue;
                }

                SyntaxReference? partReference = null;
                foreach (SyntaxReference reference in member.DeclaringSyntaxReferences)
                {
                    if (ReferenceEquals(reference.SyntaxTree, tree))
                    {
                        partReference = reference;
                        break;
                    }
                }

                if (partReference is null)
                {
                    continue;
                }

                SyntaxNode node = partReference.GetSyntax(cancellationToken);
                memberLines.Add(tree.GetLineSpan(node.Span, cancellationToken).StartLinePosition.Line + 1);
            }

            return new TypePart(Tree: tree, Path: tree.FilePath, DeclarationLine: declarationLine, MemberLines: memberLines);
        }

        private static bool IsSkippableMember(ISymbol member)
        {
            if (member is IMethodSymbol method && method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.UserDefinedOperator or MethodKind.Conversion or MethodKind.ExplicitInterfaceImplementation or MethodKind.Destructor)
            {
                return true;
            }

            return member is IPropertySymbol { IsIndexer: true };
        }
    }

    private sealed record TypeRecord(
        string TypeId,
        string DisplayName,
        string Path,
        HashSet<string> MemberNames,
        HashSet<string> InterfaceIds,
        string? BaseTypeId,
        List<TypePart> Parts);

    private sealed record TypePart(
        SyntaxTree Tree,
        string Path,
        int DeclarationLine,
        List<int> MemberLines);
}
