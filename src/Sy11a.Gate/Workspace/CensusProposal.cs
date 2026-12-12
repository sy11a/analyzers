using System.Globalization;
using System.Text;

namespace Sy11a.Gate.Workspace;

// The draft profile (0006 R-031, R-033) the census writes next to the
// census file: a globalconfig the operator can copy into the profile
// repository and approve there (R-041). The renderer is pure: it takes
// the census report, the rule kinds, the variant options and the
// header fields and returns the text; the workspace writer turns the
// text into bytes. The format is what the S3 overlay guard reads: only
// `#` comment lines, blank lines and `key = value` lines, every
// `key = value` preceded by a `# reason` directly above it, and never
// an `is_global`, `global_level` or `[section]` header. Counter
// families are driven from `census.Variants` (a counter whose family
// has no rule, e.g. `this-qualification`, still gets its option
// block); every other rule from `kinds.Entries` is classified once.
// Sections that come out empty (no lines at all, comment header
// included) are dropped, the remaining sections are joined with one
// blank line, with no trailing blank line after the last one, and
// with no section at all the output ends right after the header's
// blank line.
public static class CensusProposal
{
    // Inputs: the census report, the rule kinds, the variant options,
    // the house policy, the census file name, the repository commit
    // and the engine version. Throws `InvalidOperationException` when
    // `variant-options.json` has no entry for the winning variant of a
    // family that crosses the share threshold, and when a rule in
    // `rule-kinds.json` names a variant family the census has no row
    // for (an engine bug: every counter writes a row, even at 0 sites).
    public static string Render(
        CensusReport census,
        RuleKinds kinds,
        VariantOptions options,
        HousePolicy house,
        string censusFileName,
        string repositoryCommit,
        string engineVersion)
    {
        ArgumentNullException.ThrowIfNull(census);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(house);
        ArgumentNullException.ThrowIfNull(censusFileName);
        ArgumentNullException.ThrowIfNull(repositoryCommit);
        ArgumentNullException.ThrowIfNull(engineVersion);

        StringBuilder sb = new();
        AppendHeader(sb, censusFileName, repositoryCommit, engineVersion);

        List<(string SortKey, string Text)> optionsBlocks = [];
        List<(string SortKey, string Text)> rulesBlocks = [];
        List<(string SortKey, string Text)> noCounterBlocks = [];

        ProcessKinds(census, kinds, options, house, optionsBlocks, rulesBlocks, noCounterBlocks);

        StringBuilder sbProjects = new();
        AppendProjectLines(census, kinds, sbProjects);

        StringBuilder sbOptions = JoinSorted(optionsBlocks);
        StringBuilder sbRules = JoinSorted(rulesBlocks);
        StringBuilder sbNoCounter = JoinSorted(noCounterBlocks);

        bool first = true;
        first = AppendSectionIfNotEmpty(sb, first, "# ---- variant options ----\n", sbOptions);
        first = AppendSectionIfNotEmpty(sb, first, "# ---- rules ----\n", sbRules);
        first = AppendSectionIfNotEmpty(
            sb,
            first,
            "# ---- no variant counter (0006 R-031; each rule's reason is recorded in rule-kinds.json, #503) ----\n",
            sbNoCounter);
        _ = AppendSectionIfNotEmpty(
            sb,
            first,
            "# ---- projects below a rule's minimum C# version (0006 R-031; the overlay is global, so these rules are not turned off here: edit the profile by hand) ----\n",
            sbProjects);

        return sb.ToString();
    }

    private static void AppendHeader(StringBuilder sb, string censusFileName, string repositoryCommit, string engineVersion)
    {
        _ = sb.Append("# sy11a draft profile from the census (0006 R-033). Advisory: copy it into the profile repository and approve it there (R-041).\n");
        _ = sb.Append("# census: ").Append(censusFileName).Append('\n');
        _ = sb.Append("# commit: ").Append(repositoryCommit).Append('\n');
        _ = sb.Append("# engine: ").Append(engineVersion).Append('\n');
        _ = sb.Append('\n');
    }

    private static bool AppendSectionIfNotEmpty(StringBuilder sb, bool first, string header, StringBuilder sectionContent)
    {
        if (sectionContent.Length is 0)
        {
            return first;
        }

        if (!first)
        {
            _ = sb.Append('\n');
        }

        _ = sb.Append(header);
        _ = sb.Append(sectionContent);
        return false;
    }

    private static StringBuilder JoinSorted(List<(string SortKey, string Text)> blocks)
    {
        StringBuilder sb = new();
        if (blocks.Count is 0)
        {
            return sb;
        }

        List<(string SortKey, string Text)> ordered = [.. blocks.OrderBy(static b => b.SortKey, StringComparer.Ordinal)];
        foreach ((string _, string text) in ordered)
        {
            _ = sb.Append(text);
        }

        return sb;
    }

    private static void ProcessKinds(
        CensusReport census,
        RuleKinds kinds,
        VariantOptions options,
        HousePolicy house,
        List<(string SortKey, string Text)> optionsBlocks,
        List<(string SortKey, string Text)> rulesBlocks,
        List<(string SortKey, string Text)> noCounterBlocks)
    {
        ProcessCounterFamilies(census, kinds, options, house, optionsBlocks, rulesBlocks);

        foreach (RuleKindEntry entry in kinds.Entries)
        {
            if (entry.Kind is RuleKind.Quality)
            {
                continue;
            }

            if (entry.Variant is not null)
            {
                // Counter families above covered this rule when the
                // family has a census row (option block above the line,
                // `none` for every rule in the family below it). A
                // family in rule-kinds.json with no census row is an
                // engine bug: every counter writes a row, even at 0
                // sites, so the absence here would hide it - throw so
                // the broken census state is fixed at the source.
                if (census.Variants.Any(v => string.Equals(v.Family, entry.Variant, StringComparison.Ordinal)))
                {
                    continue;
                }

                throw new InvalidOperationException(
                    "Census is broken: rule '" + entry.Id + "' belongs to variant family '"
                    + entry.Variant + "', but the census has no row for that family.");
            }

            if (IsHouseVariantReason(entry.Reason))
            {
                (string SortKey, string Text) block = BuildCounterLessVariantBlock(entry);
                noCounterBlocks.Add(block);
            }
            else
            {
                (string SortKey, string Text)? block = BuildOtherConsistencyRuleBlock(census, entry);
                if (block is { } value)
                {
                    rulesBlocks.Add(value);
                }
            }
        }
    }

    // Counter families are driven from `census.Variants` (not from
    // `kinds.Entries`): a counter whose family has no rule, e.g.
    // `this-qualification`, would otherwise never reach the option
    // block. For each family with total sites > 0, the winning share
    // decides: at or above `CensusPolicy.VariantShare` the family's
    // option block from `variant-options.json` is added (which may
    // hold a twin rule's severity line, e.g. IDE0007 at warning for
    // `var`); below the line every consistency rule of
    // `kinds.Entries` whose `Variant` is that family is turned to
    // `none` (and a family with no matching rules adds nothing - that
    // is the "no rules to turn off" path). A family missing from
    // `variant-options.json` while above the line still throws via
    // `BuildVariantOptionBlock`; a family below the line does not,
    // since no options are looked up. Above the line, when the family
    // is in `variant-options.json` but no entry expresses the winning
    // variant, the rules of the family are turned off with a comment
    // that names the unexpressed variant instead of letting
    // `BuildVariantOptionBlock` run. When every option matches the
    // house policy, `BuildVariantOptionBlock` returns null and no
    // block is added for that family.
    private static void ProcessCounterFamilies(
        CensusReport census,
        RuleKinds kinds,
        VariantOptions options,
        HousePolicy house,
        List<(string SortKey, string Text)> optionsBlocks,
        List<(string SortKey, string Text)> rulesBlocks)
    {
        foreach (CensusVariant variantRow in census.Variants)
        {
            int total = TotalSites(variantRow);
            if (total is 0)
            {
                continue;
            }

            string winningVariantId = WinningVariant(variantRow);
            int winningSites = SitesFor(variantRow, winningVariantId);
            double share = (double)winningSites / total;
            if (share < CensusPolicy.VariantShare)
            {
                string shares = FormatShares(variantRow, total);
                string comment = "# " + variantRow.Family + ": " + shares;
                AddRulesOff(kinds, variantRow.Family, comment, rulesBlocks);
            }
            else if (options.Families.TryGetValue(variantRow.Family, out IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, string>>>? familyOptions)
                && !familyOptions.ContainsKey(winningVariantId))
            {
                AddRulesOffForUnexpressedWinner(kinds, variantRow, total, winningVariantId, rulesBlocks);
            }
            else
            {
                (string SortKey, string Text)? block = BuildVariantOptionBlock(variantRow.Family, variantRow, total, winningVariantId, options, house);
                if (block is { } value)
                {
                    optionsBlocks.Add(value);
                }
            }
        }
    }

    // Above the line, `variant-options.json` has the family but no
    // entry for the winning variant: every rule of the family gets
    // `BuildSeverityBlock` with a comment that names the family, the
    // share breakdown and the variant id no option expresses. A family
    // missing from `options.Families` entirely is not this path;
    // `BuildVariantOptionBlock` still throws in that case.
    private static void AddRulesOffForUnexpressedWinner(
        RuleKinds kinds,
        CensusVariant variantRow,
        int total,
        string winningVariantId,
        List<(string SortKey, string Text)> rulesBlocks)
    {
        string shares = FormatShares(variantRow, total);
        string comment = "# " + variantRow.Family + ": " + shares
            + ": no option expresses " + winningVariantId + ", rules off";
        AddRulesOff(kinds, variantRow.Family, comment, rulesBlocks);
    }

    // Below the line (share under `CensusPolicy.VariantShare`) and above the
    // line with no entry expressing the winner: every consistency rule of
    // `kinds.Entries` whose `Variant` is the given family gets
    // `BuildSeverityBlock` with the caller-provided comment. The caller
    // owns the comment wording so the "no option expresses X, rules off"
    // suffix stays at the one site that needs it.
    private static void AddRulesOff(
        RuleKinds kinds,
        string family,
        string comment,
        List<(string SortKey, string Text)> rulesBlocks)
    {
        foreach (RuleKindEntry ruleInFamily in RulesInFamily(kinds, family))
        {
            string text = BuildSeverityBlock(comment, ruleInFamily.Id);
            rulesBlocks.Add((ruleInFamily.Id, text));
        }
    }

    private static (string SortKey, string Text)? BuildVariantOptionBlock(
        string family,
        CensusVariant variantRow,
        int total,
        string winningVariantId,
        VariantOptions options,
        HousePolicy house)
    {
        if (!options.TryGet(family, winningVariantId, out IReadOnlyList<KeyValuePair<string, string>>? optionList))
        {
            throw new InvalidOperationException(
                "Census policy is broken: family '" + family + "' has winning variant '"
                + winningVariantId + "', but variant-options.json has no entry for it.");
        }

        string shares = FormatShares(variantRow, total);
        int winningSites = SitesFor(variantRow, winningVariantId);
        int otherPercent = (int)Math.Round((double)(total - winningSites) / total * 100, MidpointRounding.AwayFromZero);
        string commentLine = "# " + family + ": " + shares
            + ": options set to " + winningVariantId + ", "
            + otherPercent.ToString(CultureInfo.InvariantCulture) + "% of sites will warn";
        StringBuilder sb = new();
        foreach (KeyValuePair<string, string> option in optionList)
        {
            if (house.TryGet(option.Key, out string? houseValue)
                && string.Equals(houseValue, option.Value, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            _ = sb.Append(commentLine).Append('\n');
            _ = sb.Append(option.Key).Append(" = ").Append(option.Value).Append('\n');
        }

        if (sb.Length is 0)
        {
            return null;
        }

        return (family, sb.ToString());
    }

    private static (string SortKey, string Text) BuildCounterLessVariantBlock(RuleKindEntry entry)
    {
        string family = ExtractHouseVariantFamily(entry.Reason);
        string text = BuildSeverityBlock("# " + family + ": " + (entry.NoCounter ?? CensusPolicy.NoCounterReason), entry.Id);
        return (entry.Id, text);
    }

    private static (string SortKey, string Text)? BuildOtherConsistencyRuleBlock(CensusReport census, RuleKindEntry entry)
    {
        CensusRule? rule = FindRule(census.Rules, entry.Id);
        if (rule is null)
        {
            return null;
        }

        if (IsKept(rule, census.CSharpFiles))
        {
            return null;
        }

        string comment = "# " + rule.Findings.ToString(CultureInfo.InvariantCulture) + " findings in "
            + rule.Files.ToString(CultureInfo.InvariantCulture) + " files";
        string text = BuildSeverityBlock(comment, entry.Id);
        return (entry.Id, text);
    }

    private static string BuildSeverityBlock(string comment, string ruleId)
        => comment + "\ndotnet_diagnostic." + ruleId + ".severity = none\n";

    // One comment line per project that is below the minimum C# version of at
    // least one rule (#504, D-12): the project, its language version, and each
    // such rule with the version it needs, in rule-id order. The overlay is
    // global, so the draft cannot turn the rules off for that project; the
    // operator edits the profile by hand from this list.
    private static void AppendProjectLines(CensusReport census, RuleKinds kinds, StringBuilder sb)
    {
        RuleKindEntry[] versioned = [.. kinds.Entries
            .Where(static e => e.MinCSharp is not null)
            .OrderBy(static e => e.Id, StringComparer.Ordinal),];
        List<CensusProject> ordered = [.. census.Projects
            .OrderBy(static p => p.Name, StringComparer.Ordinal)
            .ThenBy(static p => p.TargetFramework, StringComparer.Ordinal),];
        foreach (CensusProject project in ordered)
        {
            if (!double.TryParse(project.LanguageVersion, NumberStyles.Float, CultureInfo.InvariantCulture, out double version))
            {
                continue;
            }

            string[] needs = [.. versioned
                .Where(e => (decimal)version < e.MinCSharp)
                .Select(static e => e.Id + " needs C# " + e.MinCSharp!.Value.ToString("0.#", CultureInfo.InvariantCulture)),];
            if (needs.Length is 0)
            {
                continue;
            }

            _ = sb.Append("# ").Append(CommentSafe(project.Name)).Append(" (").Append(CommentSafe(project.TargetFramework)).Append("): C# ").Append(CommentSafe(project.LanguageVersion))
                .Append(": ").AppendJoin(", ", needs).Append('\n');
        }
    }

    // The three values come from the scanned repository (a project file name
    // may hold a newline on Linux, U+2028 LINE SEPARATOR, or U+2029
    // PARAGRAPH SEPARATOR), so a raw line break in any of them would start
    // a new, uncommented line in the draft - and the S3 overlay guard's
    // Roslyn config parser splits on U+2028 and U+2029, so those are
    // line breaks too. U+0085 (NEXT LINE) is already a control character.
    // Every control character and every line/paragraph separator is replaced
    // with `?` so the `#` line stays the only one written. Format
    // characters (bidi controls) become `?` too, through `ShownText.Clean`.
    private static string CommentSafe(string value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        return ShownText.Clean(value);
    }

    private static IEnumerable<RuleKindEntry> RulesInFamily(RuleKinds kinds, string family)
    {
        foreach (RuleKindEntry entry in kinds.Entries)
        {
            if (entry.Variant is not null && string.Equals(entry.Variant, family, StringComparison.Ordinal))
            {
                yield return entry;
            }
        }
    }

    private static bool IsHouseVariantReason(string reason)
        => reason.StartsWith("house variant (", StringComparison.Ordinal);

    private static string ExtractHouseVariantFamily(string reason)
    {
        const string prefix = "house variant (";
        int endIndex = reason.IndexOf(')', prefix.Length, StringComparison.Ordinal);
        if (endIndex < 0)
        {
            return reason[prefix.Length..];
        }

        return reason[prefix.Length..endIndex];
    }

    private static bool IsKept(CensusRule rule, int csharpFiles)
    {
        if (rule.Findings > CensusPolicy.AlmostNoFindingsCount)
        {
            return false;
        }

        if (rule.Files > csharpFiles * CensusPolicy.AlmostNoFindingsFileShare)
        {
            return false;
        }

        return true;
    }

    private static CensusRule? FindRule(IReadOnlyList<CensusRule> rules, string ruleId)
    {
        foreach (CensusRule rule in rules)
        {
            if (string.Equals(rule.RuleId, ruleId, StringComparison.Ordinal))
            {
                return rule;
            }
        }

        return null;
    }

    private static int TotalSites(CensusVariant variant)
    {
        int total = 0;
        foreach (CensusVariantCount count in variant.Counts)
        {
            total += count.Sites;
        }

        return total;
    }

    private static int SitesFor(CensusVariant variant, string variantId)
    {
        foreach (CensusVariantCount count in variant.Counts)
        {
            if (string.Equals(count.Variant, variantId, StringComparison.Ordinal))
            {
                return count.Sites;
            }
        }

        return 0;
    }

    private static string WinningVariant(CensusVariant variant)
    {
        CensusVariantCount best = variant.Counts[0];
        for (int i = 1; i < variant.Counts.Count; i++)
        {
            CensusVariantCount current = variant.Counts[i];
            if (current.Sites > best.Sites
                || (current.Sites == best.Sites && string.CompareOrdinal(current.Variant, best.Variant) < 0))
            {
                best = current;
            }
        }

        return best.Variant;
    }

    private static string FormatShares(CensusVariant variant, int total)
    {
        List<CensusVariantCount> ordered = [.. variant.Counts
            .OrderByDescending(static c => c.Sites)
            .ThenBy(static c => c.Variant, StringComparer.Ordinal),];
        StringBuilder sb = new();
        for (int i = 0; i < ordered.Count; i++)
        {
            if (i > 0)
            {
                _ = sb.Append(", ");
            }

            CensusVariantCount count = ordered[i];
            int percent = (int)Math.Round((double)count.Sites / total * 100, MidpointRounding.AwayFromZero);
            _ = sb.Append(count.Variant).Append(' ')
                .Append(percent.ToString(CultureInfo.InvariantCulture)).Append('%');
        }

        return sb.ToString();
    }
}