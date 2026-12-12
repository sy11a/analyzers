using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Verdicts;

namespace Sy11a.Lint.Cli.Profile;

// The R-083 suppression scan (case 0006 step 7 T3): every `#pragma
// warning disable <id>` directive and every `[SuppressMessage]` /
// `[UnconditionalSuppressMessage]` attribute on a changed `.cs` line
// that names a rule the plain policy gates becomes a SY-SUPPRESS
// finding at the directive/attribute's own line, so R-011 classifies
// it as failing like any other finding on a changed line. The plain
// policy is the embedded `RuleCatalog` (the policy gate
// `ReportBuilder.Build` reads when no `catalog` is passed); step 4's
// overlay is not yet in place and `EmbeddedRuleCatalog.Value` is what
// the profile run gates with. Sites with a null RuleId (a
// non-literal `checkId`) always count, fail closed: the report names
// the ID-read failure rather than naming a wrong rule.
//
// A profile run with no changed `.cs` file builds no compilations
// and the scan is skipped, so its report stays byte-identical to
// today's schema-1 baseline.
internal static class ProfileSuppressionScan
{
    private const string SuppressRuleId = "SY-SUPPRESS";
    private const string SuppressLevel = "error";
    private const string SuppressMessagePrefix = "[SuppressMessage]";

    // Build the SY-SUPPRESS findings the suppression scan adds to the
    // check report's `Findings` before `ProfileReportBuilder` runs.
    // `compilations` is the per-run `VerdictCompilations` the verdict
    // pass owns; the scan reuses it (case 0006 step 7 T3 point 2,
    // "build the `VerdictCompilations` ... reusing the instance the
    // verdict pass uses so compilations are built at most once per
    // run"). `plainPolicy` is the embedded `RuleCatalog` the
    // `ReportBuilder.Build` call gates with; it is the policy the
    // profile mode checks against, no step 4 overlay. Returns the
    // findings in the order `compilations.ScanSuppressions` produced
    // them.
    public static IReadOnlyList<Finding> Run(
        VerdictCompilations compilations,
        WorkingTreeChange change,
        RuleCatalog plainPolicy)
    {
        ArgumentNullException.ThrowIfNull(compilations);
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(plainPolicy);

        List<string> changedCsFiles = [];
        foreach (string key in change.Lines.Files.Keys)
        {
            if (key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                changedCsFiles.Add(key);
            }
        }

        if (changedCsFiles.Count is 0)
        {
            return [];
        }

        IReadOnlyList<SuppressionSite> sites = compilations.ScanSuppressions(changedCsFiles);
        if (sites.Count is 0)
        {
            return [];
        }

        List<Finding> findings = [];
        foreach (SuppressionSite site in sites)
        {
            Finding? finding = TryBuildFinding(site, change, compilations, plainPolicy);
            if (finding is not null)
            {
                findings.Add(finding);
            }
        }

        return findings;
    }

    // Build the SY-SUPPRESS finding for a single suppression site. The
    // site is skipped when it does not touch a changed line, or when
    // it names a catalog rule that is not gated. The compiler matches
    // pragma and SuppressMessage IDs case-insensitively (`ca2000` is
    // the same diagnostic as `CA2000`, `ide0005_gen` is the same as
    // `IDE0005_gen`), but the catalog carries IDs whose source form
    // is not all upper-case (`IDE0005_gen`, `RCS1002FadeOut`); an
    // ordinal lookup of the upper-cased source ID would miss them
    // and let the suppression pass (fail open, R-083 task).
    // `TryGetGatedIdIgnoreCase` matches the catalog case-insensitively
    // and returns its own spelling, which the SY-SUPPRESS message
    // names so the operator sees the same form the gate just compared
    // against. No `ToUpperInvariant` here: upper-casing the input
    // before the catalog lookup changes the comparison from
    // case-insensitive to case-sensitive, which is the bug.
    private static Finding? TryBuildFinding(SuppressionSite site, WorkingTreeChange change, VerdictCompilations compilations, RuleCatalog plainPolicy)
    {
        if (!change.Lines.Touches(site.Path, site.StartLine, site.EndLine))
        {
            return null;
        }

        string? catalogRuleId = null;
        if (site.RuleId is not null
            && !plainPolicy.TryGetGatedIdIgnoreCase(site.RuleId, out catalogRuleId))
        {
            return null;
        }

        (IReadOnlyList<string> projects, IReadOnlyList<string> targetFrameworks) = compilations.ProjectsOf(site.Path);
        return new Finding(
            SuppressRuleId,
            SuppressLevel,
            MessageFor(site, catalogRuleId),
            site.Path,
            site.StartLine,
            site.StartColumn,
            site.EndLine,
            site.StartColumn,
            projects,
            targetFrameworks);
    }

    // The SY-SUPPRESS message naming the directive/attribute and the
    // rule it suppresses. A null `catalogRuleId` (a non-literal `checkId`
    // from an attribute site, or an unrecognised `#pragma warning disable`
    // argument) gets the dedicated fail-closed text, naming the
    // ID-read failure so the operator does not think the gate named a
    // wrong rule. Otherwise the message names the catalog's own spelling
    // (`TryGetGatedIdIgnoreCase` returned), which may differ in case from
    // the source (`ca2000` -> `CA2000`, `ide0005_gen` -> `IDE0005_gen`).
    private static string MessageFor(SuppressionSite site, string? catalogRuleId)
    {
        if (catalogRuleId is null)
        {
            if (site.Kind is "pragma")
            {
                return "#pragma warning disable with an unrecognised ID on a changed line (fails closed)";
            }

            return $"{SuppressMessagePrefix} whose checkId is not a constant string on a changed line (fails closed)";
        }

        if (site.Kind is "pragma")
        {
            return $"#pragma warning disable {catalogRuleId} on a changed line";
        }

        return $"{SuppressMessagePrefix} for {catalogRuleId} on a changed line";
    }
}