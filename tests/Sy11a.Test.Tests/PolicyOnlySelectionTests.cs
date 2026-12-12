using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The selection rows of the policy-only narrowing of `check --affected` (#1126): the narrowing is today's selection
// INTERSECTED with the owners of the changed policy rows (it narrows, it never replaces and never adds). A mixed change
// set and a change set with a path the table does not name keep today's selection (the narrowing is null, the
// selection is not touched).
//
// Today's selection of a policy change, as measured in this repository: the six policy paths belong to
// `src/Sy11a.Analyzers`, whose only ProjectReference dependent chain is Sy11a.Lint -> Sy11a.Lint.Tests /
// Sy11a.Lint.SmallTests / Sy11a.Lint.EndToEndTests. The fixture stands in for exactly that selection, so an owner
// outside the chain drops out of the narrowed selection.
public sealed class PolicyOnlySelectionTests
{
    private const string Root = "/repo";

    private const string Globalconfig = "src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.globalconfig";
    private const string TestProjectsGlobalconfig = "src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.TestProjects.globalconfig";
    private const string BannedSmall = "src/Sy11a.Analyzers/buildTransitive/BannedSymbols.Sy11a.TierSmall.txt";
    private const string BannedTestProjects = "src/Sy11a.Analyzers/buildTransitive/BannedSymbols.Sy11a.TestProjects.txt";
    private const string RuleKinds = "src/Sy11a.Analyzers/policy/rule-kinds.json";
    private const string ProfileOptions = "src/Sy11a.Analyzers/policy/profile-options.json";
    private const string VariantOptions = "src/Sy11a.Analyzers/policy/variant-options.json";

    // Today's selection for a policy change: the Sy11a.Lint chain (the dependents of Sy11a.Analyzers), nothing else.
    private static readonly string[] _todaysProjects =
    [
        "Sy11a.Lint.Tests",
        "Sy11a.Lint.SmallTests",
        "Sy11a.Lint.EndToEndTests.Affected",
        "Sy11a.Lint.EndToEndTests.Check",
        "Sy11a.Lint.EndToEndTests.Profile",
    ];

    private static TestProjectFacts Facts(string name)
    {
        return new(
            ProjectPath: $"{Root}/tests/{name}/{name}.csproj",
            IsTestProject: "true",
            IsTestingPlatformApplication: string.Empty,
            Tier: "small",
            TargetPath: $"{Root}/tests/{name}/bin/{name}.dll",
            TargetFrameworks: string.Empty,
            LangVersion: string.Empty,
            TargetFramework: string.Empty);
    }

    private static AffectedTestSelection TodaysSelection(string? fullReason = null, List<string>? buildTargets = null)
        => TodaysSelectionOf(_todaysProjects, fullReason, buildTargets);

    private static AffectedTestSelection TodaysSelectionOf(string[] projects, string? fullReason = null, List<string>? buildTargets = null)
    {
        List<TestProjectFacts> facts = [.. projects.Select(name => Facts(name))];
        List<TestProject> all = TestProjectSelector.Select(facts, allowedProjectPaths: null, Root, []);
        IReadOnlyList<RunProject> runProjects =
            [.. all.Select(project => new RunProject(project.Name, project.RepoRelativePath, "changed", Via: null))];
        return new AffectedTestSelection(all, runProjects, fullReason, buildTargets);
    }

    private static AffectedTestSelection Narrow(params string[] changedFiles)
    {
        PolicyOnlySelection? policyOnly = PolicyOnlySelection.For(changedFiles);
        Assert.NotNull(policyOnly);
        return policyOnly.Narrow(TodaysSelection());
    }

    private static string[] Narrowed(params string[] changedFiles)
    {
        AffectedTestSelection narrowed = Narrow(changedFiles);
        string[] names = [.. narrowed.TestProjects.Select(project => project.Name).Order(StringComparer.Ordinal)];
        string[] runNames = [.. narrowed.SelectedRunProjects.Select(project => project.Name).Order(StringComparer.Ordinal)];
        Assert.Equal(names, runNames);
        return names;
    }

    private static string[] Sorted(params string[] names) => [.. names.Order(StringComparer.Ordinal)];

    // The DIFFERENCE the narrowing makes, for the rows whose expected set is all five Lint projects (which equals today's
    // selection, so the set alone cannot tell a narrowing from none): today's selection WITHOUT the policy path is the full
    // chain with no policy-only line; WITH the path it is the full chain again but narrowed (its report line says 5 of 5);
    // and the same today's selection with a narrow path (profile-options) is strictly smaller. A selection that always
    // returned today's chain fails the report line (null) and the narrow-path comparison (5 projects, not 1).
    private static void AssertNarrowingIsInForce(string[] expectedWithPaths, params string[] changedFiles)
    {
        AffectedTestSelection today = TodaysSelection();
        string[] withoutPolicyPath = [.. today.TestProjects.Select(project => project.Name).Order(StringComparer.Ordinal)];
        AffectedTestSelection narrowed = Narrow(changedFiles);
        string[] withPolicyPath = [.. narrowed.TestProjects.Select(project => project.Name).Order(StringComparer.Ordinal)];
        string[] withNarrowPath = Narrowed(ProfileOptions);

        Assert.Equal(Sorted(_todaysProjects), withoutPolicyPath);
        Assert.Null(today.PolicyOnlyNote);
        Assert.Equal(expectedWithPaths, withPolicyPath);
        Assert.Equal(PolicyOnlySelection.ReportLine(withPolicyPath.Length, 5), narrowed.PolicyOnlyNote);
        Assert.Equal(Sorted("Sy11a.Lint.Tests"), withNarrowPath);
        Assert.NotEqual(withoutPolicyPath, withNarrowPath);
    }

    // Row 1: a policy-only change set selects today's selection INTERSECTED with the owners of the changed rows.

    // profile-options.json: owners {Gate.Tests, Lint.Tests}; the Lint chain holds Lint.Tests.
    [Fact]
    public void PolicyOnly_ProfileOptions_SelectsLintTestsOnly()
        => Assert.Equal(Sorted("Sy11a.Lint.Tests"), Narrowed(ProfileOptions));

    // variant-options.json: owners {Gate.Tests, Lint.EndToEndTests}; the Lint chain holds Lint.EndToEndTests.
    [Fact]
    public void PolicyOnly_VariantOptions_SelectsLintEndToEndTestsOnly()
        => Assert.Equal(Sorted("Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile"), Narrowed(VariantOptions));

    // rule-kinds.json, globalconfig, TestProjects.globalconfig: the owners include all five Lint projects.
    [Theory]
    [InlineData(RuleKinds)]
    public void PolicyOnly_PathsReadByTheWholeLintChain_SelectAllThreeLintProjects(string path)
    {
        Assert.Equal(Sorted(_todaysProjects), Narrowed(path));
        AssertNarrowingIsInForce(Sorted(_todaysProjects), path);
    }

    // The two globalconfigs: Sy11a.Lint.SmallTests copies them but its outcome does not change with their content, so
    // it owns no globalconfig row and drops out of the narrowing.
    [Theory]
    [InlineData(Globalconfig)]
    [InlineData(TestProjectsGlobalconfig)]
    public void PolicyOnly_Globalconfigs_SelectTheLintChainWithoutLintSmallTests(string path)
    {
        string[] expected = Sorted("Sy11a.Lint.Tests", "Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile");
        Assert.Equal(expected, Narrowed(path));
        AssertNarrowingIsInForce(expected, path);
    }

    // BannedSymbols*.txt: owners {the Analyzers.Tests buckets, Lint.Tests, Test.Tests}; the Lint chain holds Lint.Tests.
    [Theory]
    [InlineData(BannedSmall)]
    [InlineData(BannedTestProjects)]
    public void PolicyOnly_BannedSymbols_SelectLintTestsOnly(string path)
        => Assert.Equal(Sorted("Sy11a.Lint.Tests"), Narrowed(path));

    // Row 4: two changed policy paths select the UNION of their intersections with today's selection.
    // banned list -> {Lint.Tests}; variant-options -> {Lint.EndToEndTests}; union of the two.
    [Fact]
    public void PolicyOnly_TwoRows_SelectTheUnionOfTheirIntersections()
        => Assert.Equal(Sorted("Sy11a.Lint.Tests", "Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile"), Narrowed(BannedSmall, VariantOptions));

    // A row whose intersection is contained in the other adds nothing: banned list -> {Lint.Tests} within rule-kinds -> all five.
    [Fact]
    public void PolicyOnly_TwoRows_ASubsetRowAddsNothing()
    {
        Assert.Equal(Sorted(_todaysProjects), Narrowed(RuleKinds, BannedSmall));
        AssertNarrowingIsInForce(Sorted(_todaysProjects), RuleKinds, BannedSmall);
    }

    // All six paths: the union of the intersections is the whole Lint chain.
    [Fact]
    public void PolicyOnly_AllSixPaths_SelectTheWholeLintChain()
    {
        string[] selected = Narrowed(Globalconfig, TestProjectsGlobalconfig, BannedSmall, RuleKinds, ProfileOptions, VariantOptions);

        Assert.Equal(Sorted(_todaysProjects), selected);
        AssertNarrowingIsInForce(Sorted(_todaysProjects), Globalconfig, TestProjectsGlobalconfig, BannedSmall, RuleKinds, ProfileOptions, VariantOptions);
    }

    // The fallback: none of today's projects owns the changed row (profile-options: owners {Gate.Tests, Lint.Tests};
    // today's selection holds only Docs.SmallTests), so the intersection is empty and TODAY's selection stands - the same
    // selection, no policy-only line - instead of an empty one that would skip every test that reads the row.
    [Fact]
    public void PolicyOnly_NoOwnerInTodaysSelection_ReturnsTodaysSelectionNotAnEmptyOne()
    {
        AffectedTestSelection today = TodaysSelectionOf(["Sy11a.Docs.SmallTests"], "full: x", ["a.csproj"]);
        PolicyOnlySelection? policyOnly = PolicyOnlySelection.For([ProfileOptions]);
        Assert.NotNull(policyOnly);

        AffectedTestSelection result = policyOnly.Narrow(today);

        Assert.Same(today, result);
        Assert.Equal(["Sy11a.Docs.SmallTests"], result.TestProjects.Select(project => project.Name), StringComparer.Ordinal);
        Assert.Equal(["Sy11a.Docs.SmallTests"], result.SelectedRunProjects.Select(project => project.Name), StringComparer.Ordinal);
        Assert.Null(result.PolicyOnlyNote);
        Assert.Same(today, PolicyOnlySelection.Apply(today, [ProfileOptions]));
    }

    // profile-options -> {Lint.Tests}, variant-options -> {Lint.EndToEndTests}: the union of two narrow rows.
    [Fact]
    public void PolicyOnly_ProfileAndVariantOptions_SelectTheirTwoLintOwners()
        => Assert.Equal(Sorted("Sy11a.Lint.Tests", "Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile"), Narrowed(ProfileOptions, VariantOptions));

    [Fact]
    public void PolicyOnly_SelectedRunProjectsCarryTheRepoRelativePathAndTodaysReason()
    {
        AffectedTestSelection narrowed = Narrow(TestProjectsGlobalconfig);

        RunProject[] selected = [.. narrowed.SelectedRunProjects.OrderBy(project => project.Name, StringComparer.Ordinal)];
        RunProject[] expected =
        [
            new("Sy11a.Lint.EndToEndTests.Affected", "tests/Sy11a.Lint.EndToEndTests.Affected/Sy11a.Lint.EndToEndTests.Affected.csproj", "changed", Via: null),
            new("Sy11a.Lint.EndToEndTests.Check", "tests/Sy11a.Lint.EndToEndTests.Check/Sy11a.Lint.EndToEndTests.Check.csproj", "changed", Via: null),
            new("Sy11a.Lint.EndToEndTests.Profile", "tests/Sy11a.Lint.EndToEndTests.Profile/Sy11a.Lint.EndToEndTests.Profile.csproj", "changed", Via: null),
            new("Sy11a.Lint.Tests", "tests/Sy11a.Lint.Tests/Sy11a.Lint.Tests.csproj", "changed", Via: null),
        ];
        Assert.Equal(expected, selected);
        AssertNarrowingIsInForce(Sorted([.. expected.Select(project => project.Name)]), TestProjectsGlobalconfig);
    }

    // The run's FullReason and the build targets are today's: the narrowing narrows the tests, not the build.
    [Fact]
    public void PolicyOnly_CarriesTodaysFullReasonAndBuildTargets()
    {
        PolicyOnlySelection? policyOnly = PolicyOnlySelection.For([Globalconfig]);
        Assert.NotNull(policyOnly);

        AffectedTestSelection narrowed = policyOnly.Narrow(TodaysSelection("full: solution file changed", ["a.csproj", "b.csproj"]));

        Assert.Equal("full: solution file changed", narrowed.FullReason);
        Assert.Equal(["a.csproj", "b.csproj"], narrowed.PerProjectBuildTargets);
    }

    // The narrowing never adds: an owner today's selection did not reach (Gate.Tests, the Analyzers.Tests buckets, ...) stays out.
    [Fact]
    public void PolicyOnly_NeverAddsAnOwnerTodaysSelectionDidNotReach()
    {
        string[] selected = Narrowed(Globalconfig);

        Assert.DoesNotContain("Sy11a.Gate.Tests", selected, StringComparer.Ordinal);
        Assert.DoesNotContain("Sy11a.Analyzers.Tests.Policy", selected, StringComparer.Ordinal);
        Assert.DoesNotContain("Sy11a.Analyzers.Tests.Projects", selected, StringComparer.Ordinal);
        Assert.DoesNotContain("Sy11a.Analyzers.Tests.Tiers", selected, StringComparer.Ordinal);
        Assert.DoesNotContain("Sy11a.Catalog.Tests", selected, StringComparer.Ordinal);
        Assert.DoesNotContain("Sy11a.Catalog.SmallTests", selected, StringComparer.Ordinal);
    }

    // The report line: N is the narrowed count, M today's count (in production M is today's real count; the fixture
    // stands in for today's selection). profile-options: 1 of the 5 Lint-chain projects.
    [Fact]
    public void ReportLine_NamesTheNarrowedAndTheTodayCounts()
    {
        AffectedTestSelection today = TodaysSelection();
        PolicyOnlySelection? policyOnly = PolicyOnlySelection.For([ProfileOptions]);
        Assert.NotNull(policyOnly);
        AffectedTestSelection narrowed = policyOnly.Narrow(today);

        string line = PolicyOnlySelection.ReportLine(narrowed.TestProjects.Count, today.TestProjects.Count);

        _ = Assert.Single(narrowed.TestProjects);
        Assert.Equal(5, today.TestProjects.Count);
        Assert.Equal(Environment.NewLine + "policy-only change: 1 projects instead of 5" + Environment.NewLine, line);
        Assert.Equal(line, narrowed.PolicyOnlyNote);
    }

    // The table's owners are EXACT, per path: an owner is a project whose test outcome changes when that artifact
    // changes, so a missing owner and an extra owner both fail. The owners outside the Lint chain are dropped from the
    // selection by the intersection, but they ARE owners. The reading test per owner:
    //   Sy11a.Analyzers.Tests.*   - the three analyzer test buckets (Policy, Projects, Tiers; #1127) all pack and consume the package, so each owns what the former project owned: the analyzer tests read the shipped globalconfigs, ban lists and rule-kinds.json.
    //   Sy11a.Catalog.Tests       - PolicyTransformTests reads the real globalconfig and TestProjects.globalconfig.
    //   Sy11a.Catalog.SmallTests  - reads the main globalconfig.
    //   Sy11a.Docs.SmallTests     - DocsRuleKindsTests reads rule-kinds.json.
    //   Sy11a.Gate.Tests          - RuleKindsTests / VariantOptionsTests / ProfileOptionsTests read the policy JSONs;
    //                               the main globalconfig is read there too.
    //   Sy11a.Git.Tests           - SquashOnlyCliTests reads policy/rule-kinds.json itself.
    //   Sy11a.Lint.Tests          - ProfileHabitStepTests reads RuleKinds.Embedded (the embedded rule-kinds.json, and
    //                               through it profile-options.json), and the ban lists / globalconfigs.
    //   Sy11a.Lint.EndToEndTests  - ProfileCensusEndToEndTests asserts the draft's RCS1016 line, the
    //                               "dotnet_style_require_accessibility_modifiers = always" line and the house-value draft.
    //   Sy11a.Lint.SmallTests     - RuleKindsCompletenessTests reads rule-kinds.json. PackageConfigSnapshotTests copies the
    //                               two globalconfigs, but its outcome does not change with their content, so it owns
    //                               no globalconfig row.
    //   Sy11a.Test.Tests          - SmallTierBannedListTests loads the shipped ban lists.
    [Fact]
    public void Table_Globalconfig_OwnersAreExactlyTheProjectsThatReadIt()
    {
        Assert.Equal(
            Sorted("Sy11a.Analyzers.Tests.Policy", "Sy11a.Analyzers.Tests.Projects", "Sy11a.Analyzers.Tests.Tiers", "Sy11a.Catalog.SmallTests", "Sy11a.Catalog.Tests", "Sy11a.Gate.Tests", "Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile", "Sy11a.Lint.Tests"),
            OwnersOf(Globalconfig));
    }

    [Fact]
    public void Table_TestProjectsGlobalconfig_OwnersAreExactlyTheProjectsThatReadIt()
    {
        Assert.Equal(
            Sorted("Sy11a.Analyzers.Tests.Policy", "Sy11a.Analyzers.Tests.Projects", "Sy11a.Analyzers.Tests.Tiers", "Sy11a.Catalog.Tests", "Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile", "Sy11a.Lint.Tests"),
            OwnersOf(TestProjectsGlobalconfig));
    }

    [Theory]
    [InlineData(BannedSmall)]
    [InlineData(BannedTestProjects)]
    public void Table_BannedLists_OwnersAreExactlyTheProjectsThatReadThem(string path)
        => Assert.Equal(Sorted("Sy11a.Analyzers.Tests.Policy", "Sy11a.Analyzers.Tests.Projects", "Sy11a.Analyzers.Tests.Tiers", "Sy11a.Lint.Tests", "Sy11a.Test.Tests"), OwnersOf(path));

    [Fact]
    public void Table_RuleKinds_OwnersAreExactlyTheProjectsThatReadIt()
    {
        Assert.Equal(
            Sorted("Sy11a.Analyzers.Tests.Policy", "Sy11a.Analyzers.Tests.Projects", "Sy11a.Analyzers.Tests.Tiers", "Sy11a.Arch.SmallTests", "Sy11a.Arch.Tests.Check", "Sy11a.Arch.Tests.Duplicates", "Sy11a.Arch.Tests.Pack", "Sy11a.Arch.Tests.Profile", "Sy11a.Docs.SmallTests", "Sy11a.Gate.Tests", "Sy11a.Git.Tests", "Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile", "Sy11a.Lint.SmallTests", "Sy11a.Lint.Tests"),
            OwnersOf(RuleKinds));
    }

    [Fact]
    public void Table_ProfileOptions_OwnersAreExactlyTheProjectsThatReadIt()
        => Assert.Equal(Sorted("Sy11a.Gate.Tests", "Sy11a.Lint.Tests"), OwnersOf(ProfileOptions));

    [Fact]
    public void Table_VariantOptions_OwnersAreExactlyTheProjectsThatReadIt()
        => Assert.Equal(Sorted("Sy11a.Gate.Tests", "Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile"), OwnersOf(VariantOptions));

    private static string[] OwnersOf(string path)
    {
        IReadOnlySet<string>? owners = PolicyPathOwners.OwnersOf([path]);
        Assert.NotNull(owners);
        return [.. owners.Order(StringComparer.Ordinal)];
    }

    // Row 3 (scope): a MIXED change set keeps today's selection - there is no narrowing at all.
    [Theory]
    [InlineData(Globalconfig, "src/Sy11a.Test/Cli/CheckCommand.cs")]
    [InlineData("src/Sy11a.Test/Cli/CheckCommand.cs", ProfileOptions)]
    [InlineData(RuleKinds, VariantOptions, "docs/cases/0001-sy11a-analyzers/plan.md")]
    [InlineData(BannedSmall, "tests/Sy11a.Gate.Tests/ProjectGraphTests.cs")]
    public void Mixed_PolicyAndOtherPaths_KeepTodaysSelection(params string[] changedFiles)
    {
        Assert.Null(PolicyOnlySelection.For(changedFiles));
        AffectedTestSelection today = TodaysSelection();
        Assert.Same(today, PolicyOnlySelection.Apply(today, changedFiles));
    }

    // Row 3 (scope): a file under buildTransitive/ or policy/ the table does not name is the fail-safe: today's selection.
    [Theory]
    [InlineData("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props")]
    [InlineData("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.targets")]
    [InlineData("src/Sy11a.Analyzers/policy/new-policy.json")]
    [InlineData("src/Sy11a.Analyzers/policy/nested/rule-kinds.json")]
    [InlineData("src/Sy11a.Analyzers/buildTransitive/nested/BannedSymbols.Sy11a.TierSmall.txt")]
    public void UnknownPolicyFile_KeepsTodaysSelection(string path)
    {
        Assert.Null(PolicyOnlySelection.For([path]));
        AffectedTestSelection today = TodaysSelection();
        Assert.Same(today, PolicyOnlySelection.Apply(today, [path]));
    }

    [Theory]
    [InlineData("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props")]
    [InlineData("src/Sy11a.Analyzers/policy/new-policy.json")]
    public void UnknownPolicyFile_NextToKnownRows_KeepsTodaysSelection(string unknown)
        => Assert.Null(PolicyOnlySelection.For([Globalconfig, RuleKinds, ProfileOptions, VariantOptions, unknown]));

    // The PRODUCTION seam: CommonSteps.SelectAffectedTestProjects is what CheckCommand calls with the change set. The rows
    // above drive PolicyOnlySelection directly; this one goes through the seam, so removing the change-set argument at the
    // call site or PolicyOnlySelection.Apply from the seam fails it. Today's selection (no change set) is the full Lint chain.
    [Fact]
    public void Seam_PolicyOnlyChangeSet_NarrowsTodaysSelectionAndCarriesTheReportLine()
    {
        List<TestProjectFacts> facts = [.. _todaysProjects.Select(name => Facts(name))];
        AffectedSelection selection = new(
            AffectedKind.Projects,
            [.. _todaysProjects.Select(name => new SelectedProject(name, $"{Root}/tests/{name}/{name}.csproj", SelectionReason.Dependent, Via: "Sy11a.Analyzers"))],
            FullReason: null);

        AffectedTestSelection today = CommonSteps.SelectAffectedTestProjects(facts, selection, Root, []);
        AffectedTestSelection narrowed = CommonSteps.SelectAffectedTestProjects(facts, selection, Root, [], [ProfileOptions]);

        string[] todayNames = [.. today.TestProjects.Select(project => project.Name).Order(StringComparer.Ordinal)];
        string[] narrowedNames = [.. narrowed.TestProjects.Select(project => project.Name).Order(StringComparer.Ordinal)];
        string[] narrowedRunNames = [.. narrowed.SelectedRunProjects.Select(project => project.Name).Order(StringComparer.Ordinal)];

        Assert.Equal(Sorted(_todaysProjects), todayNames);
        Assert.Null(today.PolicyOnlyNote);
        Assert.Equal(Sorted("Sy11a.Lint.Tests"), narrowedNames);
        Assert.Equal(Sorted("Sy11a.Lint.Tests"), narrowedRunNames);
        Assert.Equal(PolicyOnlySelection.ReportLine(1, 5), narrowed.PolicyOnlyNote);
    }

    [Fact]
    public void EmptyChangeSet_KeepsTodaysSelection()
        => Assert.Null(PolicyOnlySelection.For([]));
}
