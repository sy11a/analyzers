namespace Sy11a.Test.Cli;

// The policy-path table of `check --affected` (#1126): the shipped policy
// paths and the test projects that own them.
//
// A policy-only change set (a change set that touches only the shipped
// policy) narrows today's selection to the owners of the changed paths.
//
// WHAT TODAY'S SELECTION IS: the six policy paths live in
// `src/Sy11a.Analyzers`, and `AffectedSelector` maps every changed file to
// the project that owns it and then walks the ProjectReference graph
// (`src/Sy11a.Gate/Affected/AffectedSelector.cs`). The six paths are
// therefore the `Sy11a.Analyzers` project, and today's selection of a
// policy-only change is the chain that depends on it: `Sy11a.Lint` (the
// only ProjectReference dependent of `Sy11a.Analyzers`) and its five test
// projects - `Sy11a.Lint.Tests`, `Sy11a.Lint.SmallTests` and
// the three e2e buckets `Sy11a.Lint.EndToEndTests.{Affected,Check,Profile}`. It is NOT every test project of the
// repository: a project that merely takes the analyzer package is not in
// the selection of a change to that package.
//
// WHAT THE NARROWING BUYS: the five chain projects become the ones of
// them that read the changed artifact - the chain narrowed to the projects
// whose test outcome depends on it. The chain projects that own nothing
// changed drop out of the run; their BUILD stays in it (the build is
// today's selection).
//
// THE OWNERSHIP RULE: an owner is a project whose TEST OUTCOME changes
// when that artifact changes - not a project that merely mentions it. A
// project that only COMPILES under the artifact (every project does) owns
// no row: the build outcome is the build's business, and the narrowing
// never narrows the build (the build stays today's selection).
//
// The ownership is measured, not guessed: a project owns a path when the
// test file that reads that artifact reads it, and the row below names the
// test that measures each ownership. A project that reads no repository
// policy path owns no row: `Sy11a.Gate.BuildLogger.Tests` hashes whatever
// AdditionalFiles a BUILD passes (a synthetic fixture), so it reads no
// repository policy path.
//
// A ROW NAMES EVERY OWNER, not only the owners today's selection holds:
// an owner outside today's selection drops out of the narrowing (the
// narrowing is an intersection), while an owner inside today's selection
// that the row forgets is a gate bypass - the project runs today's gate
// and does not run the narrowed one.
//
// The fallback is the fail-safe direction: a file under the policy
// directories the table does not name is owned by nobody, and a change set
// that holds one keeps today's selection - as does a change set that mixes
// a policy path with any other path.
internal static class PolicyPathOwners
{
    // The two directories the shipped policy lives in. A file under them
    // that no row names is owned by nobody (the fallback).
    public const string BuildTransitiveDirectory = "src/Sy11a.Analyzers/buildTransitive/";

    public const string PolicyDirectory = "src/Sy11a.Analyzers/policy/";

    // The six rows of the table. The order is the order of the paths they
    // name; the owners of a row are the projects that read that path. The
    // owners of a row are listed in one stable order (ordinal), and every
    // row names every owner - a row that forgets one loses that owner
    // from the narrowed selection.
    public static readonly IReadOnlyList<PolicyPathRow> Rows =
    [
        // The analyzer's own globalconfig (the house policy): the analyzer's
        // tests (the rules the policy raises and the packed file list), the
        // catalog's tests and small tests (the generated catalog's decisions
        // come from the globalconfig; DuplicateRuleTests reads the real
        // file), the gate's tests (HousePolicyTests reads the embedded house
        // policy), the lint's tests (the packed buildTransitive file list
        // and the policy hashes) and the lint's end-to-end tests (the census draft
        // writes the winning variant's option only because the house value
        // - the embedded globalconfig - differs from it).
        new(
            BuildTransitiveDirectory + "Sy11a.Analyzers.globalconfig",
            ["Sy11a.Analyzers.Tests.Policy", "Sy11a.Analyzers.Tests.Projects", "Sy11a.Analyzers.Tests.Tiers", "Sy11a.Catalog.SmallTests", "Sy11a.Catalog.Tests", "Sy11a.Gate.Tests", "Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile", "Sy11a.Lint.Tests"]),
        // The test projects' globalconfig: the analyzer's tests (the packed
        // file list and the rule kinds the file must carry), the catalog's
        // tests (PolicyTransformTests reads the real file), the lint's tests
        // (the packed buildTransitive file list and the policy hashes) and the
        // lint's end-to-end tests
        // (the inject's demoted copy of the shipped file is what relaxes
        // CA1707 in a test project).
        new(
            BuildTransitiveDirectory + "Sy11a.Analyzers.TestProjects.globalconfig",
            ["Sy11a.Analyzers.Tests.Policy", "Sy11a.Analyzers.Tests.Projects", "Sy11a.Analyzers.Tests.Tiers", "Sy11a.Catalog.Tests", "Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile", "Sy11a.Lint.Tests"]),
        // The banned lists: the analyzer's tests (TestTierBanListTests), the
        // lint's tests (the packed buildTransitive file list - a list the
        // glob names and the packed package does not carry changes it) and
        // the test tool's own tests (SmallTierBannedListTests loads the
        // EMBEDDED shipped lists).
        new(
            BuildTransitiveDirectory + "BannedSymbols*.txt",
            ["Sy11a.Analyzers.Tests.Policy", "Sy11a.Analyzers.Tests.Projects", "Sy11a.Analyzers.Tests.Tiers", "Sy11a.Lint.Tests", "Sy11a.Test.Tests"]),
        // The rule kinds: the analyzer's tests, the arch's small tests
        // (ArchProfileReportBuilderTests builds with the embedded kinds -
        // the shipped policy gives the gating metrics their warn effect),
        // the arch's test buckets (the arch tool's own run - its metric findings
        // are warnings only because the shipped policy says so), the docs'
        // small tests (DocsRuleKindsTests), the gate's tests (RuleKindsTests,
        // VariantOptionsTests), the git's tests (SquashOnlyCliTests reads
        // the repository file itself), the lint's tests
        // (ProfileHabitStepTests - the kind of a rule decides whether it
        // fails), the lint's small tests (RuleKindsCompletenessTests - the
        // only guard for the rules the policy raises through the bulk
        // severity key) and the lint's end-to-end tests (the census draft's
        // rule line comes from the kind).
        new(
            PolicyDirectory + "rule-kinds.json",
            ["Sy11a.Analyzers.Tests.Policy", "Sy11a.Analyzers.Tests.Projects", "Sy11a.Analyzers.Tests.Tiers", "Sy11a.Arch.SmallTests", "Sy11a.Arch.Tests.Check", "Sy11a.Arch.Tests.Duplicates", "Sy11a.Arch.Tests.Pack", "Sy11a.Arch.Tests.Profile", "Sy11a.Docs.SmallTests", "Sy11a.Gate.Tests", "Sy11a.Git.Tests", "Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile", "Sy11a.Lint.SmallTests", "Sy11a.Lint.Tests"]),
        // The profile options: the gate's tests (ProfileOptionsTests) and
        // the lint's tests (ProfilePackageTests - the guard accepts or
        // refuses a profile's option line by the shipped option list).
        new(
            PolicyDirectory + "profile-options.json",
            ["Sy11a.Gate.Tests", "Sy11a.Lint.Tests"]),
        // The variant options: the gate's tests (VariantOptionsTests) and
        // the lint's end-to-end tests (the census draft's option line comes
        // from the shipped variant options).
        new(
            PolicyDirectory + "variant-options.json",
            ["Sy11a.Gate.Tests", "Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile"]),
    ];

    // The row that owns the path, or null when no row names it (the
    // fallback: the change keeps today's selection).
    public static PolicyPathRow? RowFor(string repoRelativePath)
    {
        ArgumentNullException.ThrowIfNull(repoRelativePath);

        foreach (PolicyPathRow row in Rows)
        {
            if (row.Matches(repoRelativePath))
            {
                return row;
            }
        }

        return null;
    }

    // The owners of every changed path - the union over the changed paths
    // of the owners of the rows that name them - or null when the change
    // set is not policy-only. The change set is policy-only when EVERY
    // changed path is a path the table names: a change set that mixes a
    // policy path with any other path, and a change set that holds a file
    // under the policy directories the table does not name, are not
    // policy-only, and keep today's selection.
    public static IReadOnlySet<string>? OwnersOf(IReadOnlyList<string> changedFiles)
    {
        ArgumentNullException.ThrowIfNull(changedFiles);

        if (changedFiles.Count is 0)
        {
            return null;
        }

        HashSet<string> owners = [with(StringComparer.Ordinal)];
        foreach (string file in changedFiles)
        {
            PolicyPathRow? row = RowFor(file);
            if (row is null)
            {
                return null;
            }

            foreach (string owner in row.Owners)
            {
                _ = owners.Add(owner);
            }
        }

        return owners;
    }
}
