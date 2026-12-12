using System;
using System.Collections.Generic;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Analyzers.Architecture.Rules;

// The two small decisions a set makes for one UsedSymbol, lifted out of
// RuleEngine for `init` (case 0004 Shape 4). RuleEngine still calls
// SetAllows; SetDeniesMatch is the parallel iteration over the set's deny
// strings, and the underlying match is the single public `DenyMatches`
// helper that RuleEngine.DenyEntry.Matches also calls, so the two
// implementations stay byte-for-byte identical (T03 review).
public static class SetAccess
{
    public static bool SetAllows(ManifestSet set, UsedSymbol used)
    {
        if (set is null)
        {
            throw new ArgumentNullException(nameof(set));
        }

        if (used is null)
        {
            throw new ArgumentNullException(nameof(used));
        }

        foreach (ManifestAllowEntry entry in set.Allow)
        {
            if (entry.Pattern is { } pattern)
            {
                if (pattern.Matches(used.TargetNamespace))
                {
                    return true;
                }
            }
            else if (used.ContainingTypeIds.Contains(entry.Id, StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // Parallel of SetAllows for the namespace-only decision on ProjectReference edges (0004 R-021, T05).
    // Same per-entry semantics: an entry with a NamespacePattern is an N: allow matched by the namespace;
    // an entry without a pattern is a T: allow whose id must appear in the target type ids.
    public static bool SetAllowsNamespace(ManifestSet set, string targetNamespace, IReadOnlyCollection<string> targetTypeIds)
    {
        if (set is null)
        {
            throw new ArgumentNullException(nameof(set));
        }

        if (targetTypeIds is null)
        {
            throw new ArgumentNullException(nameof(targetTypeIds));
        }

        foreach (ManifestAllowEntry entry in set.Allow)
        {
            if (entry.Pattern is { } pattern)
            {
                if (pattern.Matches(targetNamespace))
                {
                    return true;
                }
            }
            else
            {
                foreach (string typeId in targetTypeIds)
                {
                    if (string.Equals(typeId, entry.Id, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public static bool SetDeniesMatch(ManifestSet set, UsedSymbol used)
    {
        if (set is null)
        {
            throw new ArgumentNullException(nameof(set));
        }

        if (used is null)
        {
            throw new ArgumentNullException(nameof(used));
        }

        foreach (string id in set.Deny)
        {
            NamespacePattern? pattern = ParseNamespacePattern(id);
            if (DenyMatches(id, pattern, used))
            {
                return true;
            }
        }

        return false;
    }

    // One deny-match definition: an `N:` id is a NamespacePattern over the
    // target namespace; a `T:` id is a containing-type id; anything else
    // matches on documentation-ID equality. This is the exact semantics
    // RuleEngine.DenyEntry has always used; SetDeniesMatch follows now.
    public static bool DenyMatches(string id, NamespacePattern? pattern, UsedSymbol used)
    {
        if (id is null)
        {
            return false;
        }

        if (pattern is not null)
        {
            return pattern.Matches(used.TargetNamespace);
        }

        if (id.Length > 0 && id[0] is 'T')
        {
            return used.ContainingTypeIds.Contains(id, StringComparer.Ordinal);
        }

        return string.Equals(used.DocumentationId, id, StringComparison.Ordinal);
    }

    private static NamespacePattern? ParseNamespacePattern(string id)
    {
        if (id.Length <= 2 || id[0] is not 'N' || id[1] is not ':')
        {
            return null;
        }

        return NamespacePattern.TryParse(id.Substring(2), out NamespacePattern? pattern) ? pattern : null;
    }
}
