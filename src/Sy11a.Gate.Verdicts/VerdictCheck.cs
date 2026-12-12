using Microsoft.CodeAnalysis;

namespace Sy11a.Gate.Verdicts;

// One verdict's lookup against the head compilations (case 0006 R-081).
// Only declarations whose syntax trees belong to the compilation count:
// metadata symbols from references never satisfy a verdict. The looked-up
// symbol must also round-trip to `entry.Symbol` exactly (ordinal): Roslyn's
// `GetSymbolsForDeclarationId` resolves a non-canonical form like
// `M:App.Legacy.First` to the same `Method` whose canonical ID is
// `M:App.Legacy.First~System.Int32`, so a verdict written that way must
// not silently match every body that compiles under the lenient lookup.
//
// Fail closed (case 0006 step 7 T3 part 1 close). Every found symbol's
// body hash has to equal `entry.BodyHash` for the verdict to be `Valid`:
// the previous "return on first match" was fail-open — one compilation
// of a multi-targeted project with the right hash was enough to silence
// a finding even when the symbol's body changed in another compilation
// (a different target framework, a sibling project that re-declares the
// same member). A verdict is therefore:
//   - `Valid` when the symbol is found (with its canonical ID) in at
//     least one compilation and EVERY found symbol's body hash matches
//     `entry.BodyHash`;
//   - `Gone` when no compilation finds the symbol at all;
//   - `Changed` when at least one compilation finds the symbol but the
//     hashes do not all agree (or, for the per-project overload, the
//     symbol is found in some compilation of a project but not in
//     every compilation of that project).
public static class VerdictCheck
{
    // Fail-closed verdict check over a flat compilation list (the
    // consumer treats every compilation as one project, so the
    // per-project consistency check is not run). `CheckAcrossProjects`
    // is the call the lint profile verdict pass makes through
    // `VerdictCompilations.CheckAll`.
    public static VerdictCheckResult Check(VerdictEntry entry, IReadOnlyList<Compilation> compilations)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(compilations);

        bool foundAnywhere = false;
        bool hashMismatchAnywhere = false;

        foreach (Compilation compilation in compilations)
        {
            foreach (ISymbol symbol in FindCanonicalSymbols(compilation, entry.Symbol))
            {
                foundAnywhere = true;

                string bodyHash = SymbolIdentity.BodyHash(symbol);
                if (!string.Equals(bodyHash, entry.BodyHash, StringComparison.Ordinal))
                {
                    hashMismatchAnywhere = true;
                }
            }
        }

        return Classify(entry, foundAnywhere, hashMismatchAnywhere);
    }

    // Fail-closed verdict check across multiple compilations with
    // per-project consistency (case 0006 step 7 T3 part 1 close): the
    // symbol must be found in every compilation of every project where
    // it is found in some compilation. A verdict for a method that the
    // `net8` target framework declares but the `net10` target framework
    // does not (an `#if NET8_0`-gated declaration) does not silently
    // survive a multi-targeted build, because `net10` is the place a
    // `#if`-drift would surface and the verdict would otherwise hide it.
    // The shape of the result is the same as `Check`: `Valid` /
    // `Changed` / `Gone`. The per-project iteration lives in
    // `VerdictCompilations.CheckAll`, which is where the project list
    // comes from.
    public static VerdictCheckResult CheckAcrossProjects(
        VerdictEntry entry,
        IReadOnlyList<Compilation> compilations,
        IReadOnlyList<string> projectNames)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(compilations);
        ArgumentNullException.ThrowIfNull(projectNames);

        if (compilations.Count != projectNames.Count)
        {
            throw new ArgumentException("compilations and projectNames must have the same length", nameof(projectNames));
        }

        Dictionary<string, List<int>> projectIndices = GroupCompilationsByProject(projectNames);
        ScanResult scan = ScanCompilations(entry, compilations);

        if (AnyProjectPartiallyMatched(projectIndices, scan.MatchingIndices))
        {
            return new VerdictCheckResult(entry, VerdictState.Changed);
        }

        return Classify(entry, scan.FoundAnywhere, scan.HashMismatchAnywhere);
    }

    // Group compilations by their project name so a project with
    // multiple target frameworks (net8, net10, ...) is checked as one
    // unit. Project names are the bare file name (no `.csproj`).
    private static Dictionary<string, List<int>> GroupCompilationsByProject(IReadOnlyList<string> projectNames)
    {
        Dictionary<string, List<int>> projectIndices = [with(StringComparer.Ordinal)];
        for (int i = 0; i < projectNames.Count; i++)
        {
            if (!projectIndices.TryGetValue(projectNames[i], out List<int>? indices))
            {
                indices = [];
                projectIndices[projectNames[i]] = indices;
            }

            indices.Add(i);
        }

        return projectIndices;
    }

    // Walk every compilation: which compilations find the symbol with
    // the entry's body hash (`MatchingIndices`), did any compilation
    // find it at all (`FoundAnywhere`), and did any found symbol's hash
    // disagree with the entry (`HashMismatchAnywhere`). The three
    // together drive the fail-closed verdict classification below.
    private static ScanResult ScanCompilations(VerdictEntry entry, IReadOnlyList<Compilation> compilations)
    {
        bool foundAnywhere = false;
        bool hashMismatchAnywhere = false;
        HashSet<int> matchingIndices = [];

        for (int i = 0; i < compilations.Count; i++)
        {
            Compilation compilation = compilations[i];
            bool anyMatchInCompilation = false;
            foreach (ISymbol symbol in FindCanonicalSymbols(compilation, entry.Symbol))
            {
                foundAnywhere = true;

                string bodyHash = SymbolIdentity.BodyHash(symbol);
                if (string.Equals(bodyHash, entry.BodyHash, StringComparison.Ordinal))
                {
                    anyMatchInCompilation = true;
                }
                else
                {
                    hashMismatchAnywhere = true;
                }
            }

            if (anyMatchInCompilation)
            {
                matchingIndices.Add(i);
            }
        }

        return new ScanResult(foundAnywhere, hashMismatchAnywhere, matchingIndices);
    }

    // Per-project consistency (fail closed across target frameworks):
    // when the symbol is found in some compilation of a project, it
    // must be found in every compilation of that project. A project
    // that never sees the symbol does not contribute to this check.
    private static bool AnyProjectPartiallyMatched(
        Dictionary<string, List<int>> projectIndices,
        HashSet<int> matchingIndices)
    {
        foreach (KeyValuePair<string, List<int>> pair in projectIndices)
        {
            List<int> indices = pair.Value;
            bool anyMatchInProject = false;
            bool allMatchInProject = true;
            foreach (int index in indices)
            {
                if (matchingIndices.Contains(index))
                {
                    anyMatchInProject = true;
                }
                else
                {
                    allMatchInProject = false;
                }
            }

            if (anyMatchInProject && !allMatchInProject)
            {
                return true;
            }
        }

        return false;
    }

    // The three pieces of state a fail-closed scan produces: was the
    // symbol found at all, was any hash mismatched, and which
    // compilations had a matching hash. A private record (not a tuple)
    // so MA0191 does not flag the constructor and a future field
    // (e.g. a per-project hash list) can be added without touching
    // every call site.
    private sealed record ScanResult(bool FoundAnywhere, bool HashMismatchAnywhere, HashSet<int> MatchingIndices);

    // The canonical-symbol iteration a fail-closed check shares: skip
    // metadata-only symbols (Roslyn would otherwise resolve a member
    // declared in a reference assembly), skip the non-canonical aliases
    // Roslyn returns for short IDs (e.g. `M:Foo.M` to a method whose
    // canonical ID is `M:Foo.M~System.Int32`), and surface one symbol
    // per `entry.Symbol` per compilation.
    private static IEnumerable<ISymbol> FindCanonicalSymbols(Compilation compilation, string entrySymbol)
    {
        foreach (ISymbol symbol in DocumentationCommentId.GetSymbolsForDeclarationId(entrySymbol, compilation))
        {
            if (symbol.DeclaringSyntaxReferences.Length is 0)
            {
                continue;
            }

            bool belongsToCompilation = false;
            foreach (SyntaxReference reference in symbol.DeclaringSyntaxReferences)
            {
                if (compilation.ContainsSyntaxTree(reference.SyntaxTree))
                {
                    belongsToCompilation = true;
                    break;
                }
            }

            if (!belongsToCompilation)
            {
                continue;
            }

            if (!string.Equals(DocumentationCommentId.CreateDeclarationId(symbol), entrySymbol, StringComparison.Ordinal))
            {
                continue;
            }

            yield return symbol;
        }
    }

    // Classify a fail-closed lookup. `foundAnywhere` covers any symbol
    // match across the iteration; `hashMismatchAnywhere` is true the
    // moment one found symbol's hash disagreed with `entry.BodyHash`.
    // Fail closed: hash disagreement is `Changed`, missing everywhere is
    // `Gone`, full agreement is `Valid`.
    private static VerdictCheckResult Classify(VerdictEntry entry, bool foundAnywhere, bool hashMismatchAnywhere)
    {
        if (!foundAnywhere)
        {
            return new VerdictCheckResult(entry, VerdictState.Gone);
        }

        if (hashMismatchAnywhere)
        {
            return new VerdictCheckResult(entry, VerdictState.Changed);
        }

        return new VerdictCheckResult(entry, VerdictState.Valid);
    }

    // Checks the entries owned by this tool (rule ID filtered by `owns`),
    // in file order, returning the results in the same order. `owns` is
    // case 0006 step 7 point 7's owned-ID set: lint passes its set,
    // arch passes its own. The list is treated as one project — the
    // per-project consistency check is in `VerdictCompilations.CheckAll`
    // (it knows the project of each compilation).
    public static IReadOnlyList<VerdictCheckResult> CheckAll(
        IReadOnlyList<VerdictEntry> entries,
        IReadOnlyList<Compilation> compilations,
        Func<string, bool> owns)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(compilations);
        ArgumentNullException.ThrowIfNull(owns);

        List<VerdictCheckResult> results = [];
        foreach (VerdictEntry entry in entries)
        {
            if (!owns(entry.Rule))
            {
                continue;
            }

            results.Add(Check(entry, compilations));
        }

        return results;
    }

    // True when any of `results` covers `key`: same rule ID, same
    // documentation ID, same body hash, state `Valid`. The caller pairs
    // this with `results` produced for its owned IDs so a finding's
    // verdict lookup never trips over an arch-owned entry.
    public static VerdictEntry? Covers(IReadOnlyList<VerdictCheckResult> results, string ruleId, SymbolKey key)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(ruleId);
        ArgumentNullException.ThrowIfNull(key);

        foreach (VerdictCheckResult result in results)
        {
            if (result.State is not VerdictState.Valid)
            {
                continue;
            }

            if (!string.Equals(result.Entry.Rule, ruleId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.Equals(result.Entry.Symbol, key.Symbol, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.Equals(result.Entry.BodyHash, key.BodyHash, StringComparison.Ordinal))
            {
                continue;
            }

            return result.Entry;
        }

        return null;
    }
}