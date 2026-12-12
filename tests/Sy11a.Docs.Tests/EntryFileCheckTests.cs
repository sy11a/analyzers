using System.Text.Json;
using Sy11a.Docs.Rules;
using Sy11a.Gate;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The entry-file rule SYD0001 and the advisory signal <c>agents-md-alone</c> through <c>check --full</c> on fixture repositories
/// (case 0009 R-020, R-021, R-022, S-1, and the end-to-end order of issue 715).
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class EntryFileCheckTests
{
    private const string Agents = "AGENTS.md=# Agents\n";

    // Three levels whose findings the rule emits in the order of their directories ("", "a", "a-b") while the reference (R-002) orders
    // them by path: '-' (0x2D) sorts before '/' (0x2F), so a-b/CLAUDE.md comes before a/CLAUDE.md. The index holds them in path order.
    private static readonly string[] _nestedLevels = ["CLAUDE.md=# Claude\n", "a/CLAUDE.md=# Claude\n", "a/AGENTS.md=# Agents\n", "a-b/CLAUDE.md=# Claude\n"];

    // The rule under test, looked up by its id.
    private static RuleInfo EntryFile => DocsRuleTable.All.Single(rule => rule.Id is "SYD0001");

    // The text of the settings file that names the CLAUDE.md form, or no settings file when no form is given.
    private static string? Settings(string? form)
        => form is null ? null : """{"schemaVersion": 1, "docs": {"claudeMdForm": """ + $"\"{form}\"" + "}}";

    // The pair of one level: the AGENTS.md and a CLAUDE.md that is a regular file ("regular") or a link in the index ("symlink").
    private static async Task<CheckedRepository> CheckPairAsync(string kind, string claude, string? form = null)
    {
        if (kind is "symlink")
        {
            return await RepositoryChecks.CheckAsync([Agents], ["CLAUDE.md=" + claude], Settings(form));
        }

        // The pair of one level with a CLAUDE.md that is a regular file.
        return await RepositoryChecks.CheckAsync([Agents, "CLAUDE.md=" + claude], links: null, Settings(form));
    }

    // The run exited one with exactly the one SYD0001 finding on the path: its message holds the part, the Markdown report carries it
    // with the rule and the SARIF has the one result with the rule listed. A CLAUDE.md that imports a file the repository does not hold
    // is also an import that does not resolve: the SYD0005 results (as "rule path line") stand next to it, and no other result. A CLAUDE.md
    // link to such a file is no SYD0005 result: SYD0001 owns the broken link of the entry file of a level (#774).
    private static void AssertFinding(CheckedRepository outcome, string path, string messagePart, IEnumerable<string> imports)
    {
        outcome.Run.AssertExit(1);
        Assert.Contains("## `SYD0001`: entry-file form", outcome.Run.Output, StringComparison.Ordinal);
        Assert.Contains("- `" + path + "`:1: ", outcome.Run.Output, StringComparison.Ordinal);
        Assert.Contains(messagePart, outcome.Run.Output, StringComparison.Ordinal);
        Assert.Equal(["SYD0001 " + path + " 1", .. imports], outcome.Results(), StringComparer.Ordinal);
        JsonElement result = Assert.Single(DocsRun.Results(outcome.Sarif).EnumerateArray(), candidate => candidate.GetProperty("ruleId").GetString() is "SYD0001");
        Assert.Equal("error", result.GetProperty("level").GetString());
        Assert.Contains(messagePart, result.GetProperty("message").GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Contains("SYD0001", DocsRun.Rules(outcome.Sarif).EnumerateArray().Select(rule => rule.GetProperty("id").GetString()), StringComparer.Ordinal);
    }

    // The run exited zero with no result and no rule, and the agents-md-alone signals stand on exactly the paths, in the order of the
    // report. The load-set-drift signals of the same fixtures are LoadSetDriftCheckTests' (R-083).
    private static void AssertClean(CheckedRepository outcome, string[] signalPaths)
    {
        outcome.Run.AssertExit(0);
        Assert.StartsWith("sy11a-docs: clean", outcome.Run.Output, StringComparison.Ordinal);
        Assert.Equal(0, DocsRun.Results(outcome.Sarif).GetArrayLength());
        Assert.Equal(0, DocsRun.Rules(outcome.Sarif).GetArrayLength());
        Assert.Equal(signalPaths, AloneSignalPaths(outcome), StringComparer.Ordinal);
    }

    // The paths of the agents-md-alone signals of the run, in the order of the report.
    private static IEnumerable<string?> AloneSignalPaths(CheckedRepository outcome)
        => outcome.Advisory().EnumerateArray().Where(signal => signal.GetProperty("kind").GetString() is "agents-md-alone").Select(signal => signal.GetProperty("path").GetString());

    // Fixture repositories (tracked files, index-only symbolic links, gitlinks) that are clean, with the paths of their agents-md-alone signals.
    public static TheoryData<string[], string[], string[], string[]> CleanFixtures { get; } = new()
    {
        // The gitlink is no CLAUDE.md, so the AGENTS.md stands alone.
        { ["AGENTS.md=# Agents\n"], [], ["CLAUDE.md"], ["AGENTS.md"] },
        // A gitlink named AGENTS.md alone is no level.
        { [], [], ["AGENTS.md"], [] },
        // A CLAUDE.md among the rules or the agents is no entry file of a level: the project file of a directory is the CLAUDE.md of its
        // own .claude/ directory only (issue #736).
        { [".claude/rules/CLAUDE.md=# Claude\n"], [], [], [] },
        { [".claude/agents/CLAUDE.md=# Claude\n"], [], [], [] },
        { ["AGENTS.md=# Agents\n", ".claude/rules/CLAUDE.md=# Claude\n", ".claude/agents/CLAUDE.md=# Claude\n"], [], [], ["AGENTS.md"] },
        // Only the AGENTS.md files that stand alone get a signal.
        { ["AGENTS.md=# Agents\n", "docs/AGENTS.md=# Agents\n", "docs/api/AGENTS.md=# Agents\n", "docs/api/CLAUDE.md=@AGENTS.md\n"], ["CLAUDE.md=AGENTS.md"], [], ["docs/AGENTS.md"] },
        // A symlink pair below the root is judged at its own level.
        { ["AGENTS.md=# Agents\n", "docs/AGENTS.md=# Agents\n"], ["CLAUDE.md=AGENTS.md", "docs/CLAUDE.md=AGENTS.md"], [], [] },
        // An AGENTS.md that is itself a symlink pairs with a pointer.
        { ["README.md=# Agents\n", "CLAUDE.md=@AGENTS.md\n"], ["AGENTS.md=README.md"], [], [] },
    };

    // Fixture repositories with exactly one SYD0001 finding: its path, a part of its message and the SYD0005 results next to it. None of
    // them has an advisory signal.
    public static TheoryData<string[], string[], string[], string, string, string[]> OneFindingFixtures { get; } = new()
    {
        { ["CLAUDE.md=# Claude\n"], [], [], "CLAUDE.md", "CLAUDE.md has no AGENTS.md next to it", [] },
        // A gitlink named AGENTS.md does not count as the AGENTS.md.
        { ["CLAUDE.md=# Claude\n"], [], ["AGENTS.md"], "CLAUDE.md", "CLAUDE.md has no AGENTS.md next to it", [] },
        // A valid root pair with an invalid nested pair: one finding on the nested file.
        {
            ["AGENTS.md=# Agents\n", "docs/CLAUDE.md=# Claude\n", "docs/AGENTS.md=# Agents\n", "src/AGENTS.md=# Agents\n", "src/CLAUDE.md=@AGENTS.md\n"],
            ["CLAUDE.md=AGENTS.md"],
            [],
            "docs/CLAUDE.md",
            "CLAUDE.md and AGENTS.md are both instruction files",
            []
        },
        // A symlink pair below the root is judged at its own level: its target is not resolved against the root.
        { ["AGENTS.md=# Agents\n", "docs/AGENTS.md=# Agents\n"], ["CLAUDE.md=AGENTS.md", "docs/CLAUDE.md=../AGENTS.md"], [], "docs/CLAUDE.md", "CLAUDE.md is a symlink to '../AGENTS.md'", [] },
    };

    // The pair of one level under a claudeMdForm (null: no settings file), the CLAUDE.md a regular file or a link in the index, with the
    // part of the one finding's message, a text the report must not hold (null: none) and the SYD0005 results next to the finding.
    public static TheoryData<string?, string, string, string, string?, string[]> OneFindingPairs { get; } = new()
    {
        // A regular CLAUDE.md that is not the pointer.
        { null, "regular", "# Claude\n", "CLAUDE.md and AGENTS.md are both instruction files", null, [] },
        { null, "regular", "@AGENTS.md\nand more\n", "CLAUDE.md and AGENTS.md are both instruction files", null, [] },
        { null, "regular", "# Claude\n@AGENTS.md\n", "CLAUDE.md and AGENTS.md are both instruction files", null, [] },
        { null, "regular", "@AGENTS.md\n@AGENTS.md\n", "CLAUDE.md and AGENTS.md are both instruction files", null, [] },
        { null, "regular", "@agents.md\n", "CLAUDE.md and AGENTS.md are both instruction files", null, ["SYD0005 CLAUDE.md 1"] },
        { null, "regular", "@docs/AGENTS.md\n", "CLAUDE.md and AGENTS.md are both instruction files", null, ["SYD0005 CLAUDE.md 1"] },
        // A symlink to another target names the target. A target the repository does not hold is no SYD0005 result: the broken link of
        // the entry file of a level is SYD0001's (#774).
        { null, "symlink", "docs/OTHER.md", "CLAUDE.md is a symlink to 'docs/OTHER.md': the target must be exactly AGENTS.md", null, [] },
        { null, "symlink", "agents.md", "CLAUDE.md is a symlink to 'agents.md': the target must be exactly AGENTS.md", null, [] },
        { null, "symlink", "./AGENTS.md", "CLAUDE.md is a symlink to './AGENTS.md': the target must be exactly AGENTS.md", null, [] },
        { null, "symlink", "a b", "CLAUDE.md is a symlink to 'a b': the target must be exactly AGENTS.md", null, [] },
        // An empty or blank CLAUDE.md has its own message.
        { null, "regular", "  \n\r\n\t\n", "CLAUDE.md is empty:", "both instruction files", [] },
        { null, "regular", "\uFEFF", "CLAUDE.md is empty:", "both instruction files", [] },
        { null, "regular", string.Empty, "CLAUDE.md is empty:", "both instruction files", [] },
        // A form that claudeMdForm does not allow has the narrowing message.
        { "symlink", "regular", "@AGENTS.md\n", "CLAUDE.md is a pointer to AGENTS.md, and claudeMdForm allows only the symlink form", null, [] },
        { "pointer", "symlink", "AGENTS.md", "CLAUDE.md is a symlink to AGENTS.md, and claudeMdForm allows only the pointer form", null, [] },
        // A form that is not allowed at all keeps its own message under a narrowing setting.
        { "symlink", "regular", "# Claude\n", "CLAUDE.md and AGENTS.md are both instruction files", "claudeMdForm allows only", [] },
        { "pointer", "regular", "# Claude\n", "CLAUDE.md and AGENTS.md are both instruction files", "claudeMdForm allows only", [] },
        { "pointer", "symlink", "./AGENTS.md", "CLAUDE.md is a symlink to './AGENTS.md'", "claudeMdForm allows only", [] },
    };

    // The pairs of one level that are clean under a claudeMdForm (null: no settings file): every allowed form, and the forms a setting allows.
    public static TheoryData<string?, string, string> CleanPairs { get; } = new()
    {
        { null, "symlink", "AGENTS.md" },
        { null, "regular", "@AGENTS.md" },
        { null, "regular", "@AGENTS.md\n" },
        { null, "regular", "@AGENTS.md\r\n" },
        { null, "regular", "\uFEFF@AGENTS.md\n" },
        { null, "regular", "\uFEFF@AGENTS.md\r\n" },
        { null, "regular", "\n\r\n  \n@AGENTS.md\n\n\n" },
        { null, "regular", "@AGENTS.md \t \n" },
        { null, "regular", "  @AGENTS.md\r\n\r\n" },
        { "any", "regular", "@AGENTS.md\n" },
        { "any", "symlink", "AGENTS.md" },
        { "symlink", "symlink", "AGENTS.md" },
        { "pointer", "regular", "@AGENTS.md\n" },
    };

    [Theory]
    [MemberData(nameof(CleanFixtures))]
    public async Task AFixtureWithNoFindingIsCleanWithTheSignalsOfItsLoneAgentsFilesAsync(IEnumerable<string> files, IEnumerable<string> links, IEnumerable<string> gitlinks, IEnumerable<string> signalPaths)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([.. files], [.. links], gitlinks: [.. gitlinks]);

        AssertClean(outcome, [.. signalPaths]);
    }

    [Theory]
    [MemberData(nameof(OneFindingFixtures))]
    public async Task AFixtureWithOneWrongLevelHasOneFindingAndNoSignalAsync(
        IEnumerable<string> files,
        IEnumerable<string> links,
        IEnumerable<string> gitlinks,
        string path,
        string messagePart,
        IEnumerable<string> imports)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([.. files], [.. links], gitlinks: [.. gitlinks]);

        AssertFinding(outcome, path, messagePart, imports);
        Assert.Equal(0, outcome.Advisory().GetArrayLength());
    }

    [Theory]
    [MemberData(nameof(OneFindingPairs))]
    public async Task APairInAFormThatIsNotAllowedIsOneFindingWithItsMessageAsync(
        string? form,
        string kind,
        string content,
        string messagePart,
        string? absent,
        IEnumerable<string> imports)
    {
        using CheckedRepository outcome = await CheckPairAsync(kind, content, form);

        AssertFinding(outcome, "CLAUDE.md", messagePart, imports);
        if (absent is not null)
        {
            Assert.DoesNotContain(absent, outcome.Run.Output, StringComparison.Ordinal);
        }

        AssertFormHeader(outcome, form);
    }

    [Theory]
    [MemberData(nameof(CleanPairs))]
    public async Task APairInAnAllowedFormIsCleanWithNoSignalAsync(string? form, string kind, string content)
    {
        using CheckedRepository outcome = await CheckPairAsync(kind, content, form);

        AssertClean(outcome, []);
        AssertFormHeader(outcome, form);
    }

    [Fact]
    public async Task ALongSymlinkTargetIsCutAndItsControlCharactersAreReplacedAsync()
    {
        string target = "bad\u0001na\nme" + new string('x', 300);

        using CheckedRepository outcome = await CheckPairAsync("symlink", target);

        // The first 200 characters of the target, each control character (the U+0001 and the newline) as '?'.
        string message = "CLAUDE.md is a symlink to 'bad?na?me" + new string('x', 191) + "': the target must be exactly AGENTS.md";
        AssertFinding(outcome, "CLAUDE.md", message, []);
        Assert.Contains("- `CLAUDE.md`:1: " + message, outcome.Run.Output, StringComparison.Ordinal);
        Assert.Equal(message, DocsRun.Results(outcome.Sarif)[0].GetProperty("message").GetProperty("text").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("# Claude has its own instructions here\n")]
    public async Task S1_TheIndexSymlinkWinsOverAnyFileOnTheDiskAsync(string? diskText)
    {
        // The index holds CLAUDE.md as a link to AGENTS.md; the disk holds the nine bytes of the target as text (core.symlinks=false)
        // or a regular file of other text.
        using GitFixture fixture = await GitFixture.CreateWithClaudePointerAsync();
        string claudeOnDisk = Path.Combine(fixture.Root, "CLAUDE.md");
        if (diskText is null)
        {
            Assert.Equal("AGENTS.md", await File.ReadAllTextAsync(claudeOnDisk, TestContext.Current.CancellationToken));
            Assert.Equal(9, new FileInfo(claudeOnDisk).Length);
        }
        else
        {
            _ = fixture.Write("CLAUDE.md", diskText);
        }

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertExit(0);
        Assert.StartsWith("sy11a-docs: clean", run.Output, StringComparison.Ordinal);
        using JsonDocument sarif = run.ReadSarif();
        Assert.Equal(0, DocsRun.Results(sarif).GetArrayLength());
    }

    [Fact]
    public async Task FindingsAtSeveralLevelsFollowTheOrderOfTheReferenceAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(_nestedLevels);

        outcome.Run.AssertExit(1);
        Assert.StartsWith("sy11a-docs: 3 findings in 1 rule", outcome.Run.Output, StringComparison.Ordinal);
        Assert.Equal(["SYD0001 CLAUDE.md 1", "SYD0001 a-b/CLAUDE.md 1", "SYD0001 a/CLAUDE.md 1"], outcome.Results());
        int[] positions = [.. outcome.Paths().Select(path => outcome.Run.Output.IndexOf("- `" + path + "`:1: ", StringComparison.Ordinal))];
        Assert.All(positions, position => Assert.True(position >= 0, outcome.Run.Output));
        Assert.Equal(positions.Order(), positions);
    }

    [Fact]
    public async Task TheReportListsExactlyTheRulesOfTheResultsInTheOrderOfTheReferenceAsync()
    {
        // Issue 715, the part a single rule can show: the rules list holds SYD0001 alone, with its why/do/not, and the results are in
        // the order of the rule id, path, line and column (the order itself: FindingsAtSeveralLevelsFollowTheOrderOfTheReferenceAsync).
        // The part with several rules: ReportOrderTests.
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(_nestedLevels);

        JsonElement rule = Assert.Single(DocsRun.Rules(outcome.Sarif).EnumerateArray());
        DocsRun.AssertRuleText(rule, EntryFile);
        Assert.Equal(["SYD0001"], DocsRun.Results(outcome.Sarif).EnumerateArray().Select(result => result.GetProperty("ruleId").GetString()).Distinct(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    // A non-default form is printed in the settings header and listed in the SARIF; the default one (or none: null) is neither.
    private static void AssertFormHeader(CheckedRepository outcome, string? form)
    {
        string[] headerLines = [.. outcome.Run.Output.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.StartsWith("- setting: ", StringComparison.Ordinal))];
        JsonElement settings = DocsRun.Properties(outcome.Sarif).GetProperty("sy11a.settings");
        if (form is null or "any")
        {
            Assert.Empty(headerLines);
            Assert.Equal(0, settings.GetArrayLength());
            return;
        }

        string line = Assert.Single(headerLines);
        Assert.Contains("any → " + form, line, StringComparison.Ordinal);
        JsonElement setting = Assert.Single(settings.EnumerateArray());
        Assert.Equal(("docs.claudeMdForm", "any", form), (setting.GetProperty("key").GetString(), setting.GetProperty("default").GetString(), setting.GetProperty("value").GetString()));
    }

    [Fact]
    public async Task AnAgentsFileAloneIsCleanWithOneAdvisorySignalAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents]);

        AssertClean(outcome, ["AGENTS.md"]);
        Assert.Contains("## Advisory (not gated)", outcome.Run.Output, StringComparison.Ordinal);
        Assert.Contains("- agents-md-alone `AGENTS.md`: ", outcome.Run.Output, StringComparison.Ordinal);
        JsonElement signal = Assert.Single(outcome.Advisory().EnumerateArray());
        Assert.Equal(("agents-md-alone", "AGENTS.md"), (signal.GetProperty("kind").GetString(), signal.GetProperty("path").GetString()));
        Assert.False(signal.TryGetProperty("line", out _));
        Assert.StartsWith("AGENTS.md has no CLAUDE.md file next to it: ", signal.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("CLAUDE.local.md", signal.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    // Fixture repositories (tracked files, index-only symbolic links) whose AGENTS.md is a symlink, with the SYD0001 results as
    // "SYD0001 path:line: message" and the paths of the agents-md-alone signals (#743: only a link to a tracked file of the repository counts).
    public static TheoryData<string[], string[], string[], string[]> AgentsLinkFixtures { get; } = new()
    {
        // The CLAUDE.md that links to the broken AGENTS.md is not a finding of its own.
        {
            [],
            ["CLAUDE.md=AGENTS.md", "AGENTS.md=missing.md"],
            ["SYD0001 AGENTS.md:1: AGENTS.md is a symlink, and the symlink target 'missing.md' does not resolve to a tracked file: AGENTS.md is no entry file of this level"],
            []
        },
        {
            [],
            ["AGENTS.md=../outside.md"],
            ["SYD0001 AGENTS.md:1: AGENTS.md is a symlink, and the symlink target '../outside.md' leaves the repository: AGENTS.md is no entry file of this level"],
            []
        },
        {
            [],
            ["AGENTS.md=a.md", "a.md=AGENTS.md"],
            ["SYD0001 AGENTS.md:1: AGENTS.md is a symlink, and the symlinks from 'AGENTS.md' form a loop: AGENTS.md is no entry file of this level"],
            []
        },
        // A broken AGENTS.md alone: the finding, and no advisory signal (the link is no entry file).
        {
            [],
            ["AGENTS.md=missing.md"],
            ["SYD0001 AGENTS.md:1: AGENTS.md is a symlink, and the symlink target 'missing.md' does not resolve to a tracked file: AGENTS.md is no entry file of this level"],
            []
        },
        // A regular CLAUDE.md next to the broken AGENTS.md is no second finding: the broken link is the only result of its level.
        {
            ["CLAUDE.md=# Claude instructions\n"],
            ["AGENTS.md=missing.md"],
            ["SYD0001 AGENTS.md:1: AGENTS.md is a symlink, and the symlink target 'missing.md' does not resolve to a tracked file: AGENTS.md is no entry file of this level"],
            []
        },
        // A nested level is judged on its own (R-022).
        {
            ["AGENTS.md=# Agents\n"],
            ["CLAUDE.md=AGENTS.md", "sub/AGENTS.md=missing.md"],
            ["SYD0001 sub/AGENTS.md:1: AGENTS.md is a symlink, and the symlink target 'missing.md' does not resolve to a tracked file: AGENTS.md is no entry file of this level"],
            []
        },
        // A chain of two links that ends at a tracked regular file resolves.
        { ["docs/real.md=# Agents\n"], ["AGENTS.md=a.md", "a.md=docs/real.md", "CLAUDE.md=AGENTS.md"], [], [] },
        // A link to a tracked regular file is the entry file of its level.
        { ["docs/real.md=# Agents\n"], ["AGENTS.md=docs/real.md", "CLAUDE.md=AGENTS.md"], [], [] },
    };

    [Theory]
    [MemberData(nameof(AgentsLinkFixtures))]
    public async Task AnAgentsSymlinkIsAnEntryFileOnlyWhenItResolvesToATrackedFileAsync(
        IEnumerable<string> files,
        IEnumerable<string> links,
        IEnumerable<string> messages,
        IEnumerable<string> signalPaths)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([.. files], [.. links]);

        outcome.AssertRuleMessages("SYD0001", messages);
        Assert.Equal(signalPaths, AloneSignalPaths(outcome), StringComparer.Ordinal);
    }

    [Fact]
    public async Task AnAgentsSymlinkToAGitlinkIsAFindingAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([], ["AGENTS.md=sub"], gitlinks: ["sub"]);

        outcome.AssertRuleMessages(
            "SYD0001",
            ["SYD0001 AGENTS.md:1: AGENTS.md is a symlink, and the symlink target 'sub' does not resolve to a tracked file: AGENTS.md is no entry file of this level"]);
    }

    [Fact]
    public async Task AnAgentsSymlinkToAFileThatIsOnTheDiskButNotTrackedIsAFindingAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync();
        _ = await fixture.TrackAsAsync("120000", "AGENTS.md", "untracked.md");
        _ = fixture.Write("untracked.md", "# Agents\n");

        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(fixture);

        outcome.AssertRuleMessages(
            "SYD0001",
            ["SYD0001 AGENTS.md:1: AGENTS.md is a symlink, and the symlink target 'untracked.md' does not resolve to a tracked file: AGENTS.md is no entry file of this level"]);
    }

    [Fact]
    public async Task ABlobOfTheClaudeLinkThatGitCannotReadExitsTwoWithSyGitAsync()
    {
        // The index names a blob that the object store does not hold: the rule reads the link target through git, and git fails.
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(Agents);
        _ = await fixture.GitAsync("update-index", "--add", "--cacheinfo", "120000,1111111111111111111111111111111111111111,CLAUDE.md");

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertFailed("SY-GIT");
        // The SY-GIT comes after the snapshot loaded (issue #702): the root of the repository is known, and the SARIF is the default one.
        Assert.StartsWith(fixture.Root, run.DefaultSarifPath(), StringComparison.Ordinal);
        run.AssertErrorSarif("SY-GIT");
    }

    // Fixture repositories (tracked files, index-only symbolic links, gitlinks) with a `CONTEXT.md`, the findings of the run as
    // "rule path:line: message" and the paths of their agents-md-alone signals (ruling of the review 2026-10-28, #949): the
    // `CONTEXT.md` is the entry file of opencode alone, and no harness of the other two reads it.
    public static TheoryData<string[], string[], string[], string[], string[]> ContextFixtures { get; } = new()
    {
        // A `CONTEXT.md` alone at the root: the pair rule of the third name, and no other finding.
        {
            ["CONTEXT.md=# Context\n"],
            [],
            [],
            ["SYD0001 CONTEXT.md:1: CONTEXT.md has no AGENTS.md next to it: Codex and Claude Code do not read CONTEXT.md"],
            []
        },
        // A `CONTEXT.md` that is a link to a tracked file: the link is fine, and the pair rule of the third name stands alone.
        {
            ["shared/x.md=# Context\n"],
            ["docs/CONTEXT.md=../shared/x.md"],
            [],
            ["SYD0001 docs/CONTEXT.md:1: CONTEXT.md has no AGENTS.md next to it: Codex and Claude Code do not read CONTEXT.md"],
            []
        },
        // A `CONTEXT.md` that points at no file: the finding of the link, and no other finding of the level.
        {
            [],
            ["docs/CONTEXT.md=../gone/x.md"],
            [],
            ["SYD0001 docs/CONTEXT.md:1: CONTEXT.md is a symlink, and the symlink target '../gone/x.md' does not resolve to a tracked file: CONTEXT.md is no entry file of this level"],
            []
        },
        // A `CONTEXT.md` next to an `AGENTS.md`: no harness loads it, and it is no item of the inventory.
        {
            ["AGENTS.md=# Agents\n", "CONTEXT.md=# Context\n"],
            [],
            [],
            [],
            ["AGENTS.md"]
        },
        // A `CONTEXT.md` next to a dangling `AGENTS.md`: the link names no file, opencode falls through it and loads the `CONTEXT.md`,
        // and the level reports the broken link of the `AGENTS.md` alone (ruling of the review 2026-10-28, #949).
        {
            ["CONTEXT.md=# Context\n[x](gone.md)\n"],
            ["AGENTS.md=missing.md"],
            [],
            [
                "SYD0001 AGENTS.md:1: AGENTS.md is a symlink, and the symlink target 'missing.md' does not resolve to a tracked file: AGENTS.md is no entry file of this level",
                "SYD0006 CONTEXT.md:2: the link gone.md does not resolve to a tracked file or directory",
            ],
            []
        },
        // A `CONTEXT.md` next to a `CLAUDE.md`: no harness loads it, and the finding of the `CLAUDE.md` stands on its own.
        {
            ["CLAUDE.md=# Claude\n", "CONTEXT.md=# Context\n"],
            [],
            [],
            ["SYD0001 CLAUDE.md:1: CLAUDE.md has no AGENTS.md next to it: Codex and opencode do not read CLAUDE.md"],
            []
        },
        // A gitlink named `CONTEXT.md` is no file of the repository: it is no item, no level and no finding.
        {
            [],
            [],
            ["CONTEXT.md"],
            [],
            []
        },
    };

    [Theory]
    [MemberData(nameof(ContextFixtures))]
    public async Task AContextFileIsTheEntryFileOfOpencodeAloneAsync(
        IEnumerable<string> files,
        IEnumerable<string> links,
        IEnumerable<string> gitlinks,
        IEnumerable<string> messages,
        IEnumerable<string> signalPaths)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([.. files], [.. links], gitlinks: [.. gitlinks]);

        outcome.AssertMessages(messages);
        Assert.Equal(signalPaths, AloneSignalPaths(outcome), StringComparer.Ordinal);
    }

    // Fixture repositories (tracked files, index-only symbolic links, gitlinks) with the second spelling of the project file, the findings
    // of the run as "rule path:line: message" and the paths of their agents-md-alone signals (issue #736): the `CLAUDE.md` of a `.claude/`
    // directory is the project file of the directory above it, and it pairs with the `AGENTS.md` of that directory under the two forms of
    // R-020 with the paths adjusted.
    public static TheoryData<string[], string[], string[], string[], string[]> ProjectFileFixtures { get; } = new()
    {
        // The symlink form of the project file: the target is the AGENTS.md of the directory above the .claude/ directory, and Claude Code
        // reads the file, so the AGENTS.md does not stand alone.
        { ["AGENTS.md=# Agents\n"], [".claude/CLAUDE.md=../AGENTS.md"], [], [], [] },
        // The pointer form of the project file: the only non-blank line is @../AGENTS.md.
        { ["AGENTS.md=# Agents\n", ".claude/CLAUDE.md=@../AGENTS.md\n"], [], [], [], [] },
        // The same two forms below the root: the project file of a level pairs with the AGENTS.md of its own level.
        { ["AGENTS.md=# Agents\n", "docs/AGENTS.md=# Agents\n"], ["CLAUDE.md=AGENTS.md", "docs/.claude/CLAUDE.md=../AGENTS.md"], [], [], [] },
        // A project file without an AGENTS.md: the instructions of the level reach Claude Code alone.
        {
            [".claude/CLAUDE.md=# Claude\n"],
            [],
            [],
            ["SYD0001 .claude/CLAUDE.md:1: .claude/CLAUDE.md has no AGENTS.md in the directory above its .claude directory: Codex and opencode do not read .claude/CLAUDE.md"],
            []
        },
        {
            ["docs/.claude/CLAUDE.md=# Claude\n"],
            [],
            [],
            ["SYD0001 docs/.claude/CLAUDE.md:1: .claude/CLAUDE.md has no AGENTS.md in the directory above its .claude directory: Codex and opencode do not read .claude/CLAUDE.md"],
            []
        },
        // A project file of the wrong form next to an AGENTS.md: two instruction files, and no agents-md-alone signal, for Claude Code
        // reads the project file and falls back to no AGENTS.md.
        {
            ["AGENTS.md=# Agents\n", ".claude/CLAUDE.md=# Claude\n"],
            [],
            [],
            ["SYD0001 .claude/CLAUDE.md:1: .claude/CLAUDE.md and AGENTS.md are both instruction files: Claude Code reads only .claude/CLAUDE.md, opencode only AGENTS.md"],
            []
        },
        // A project file whose link names the wrong target: the target must be exactly ../AGENTS.md, and SYD0001 owns the link alone.
        {
            ["AGENTS.md=# Agents\n"],
            [".claude/CLAUDE.md=AGENTS.md"],
            [],
            ["SYD0001 .claude/CLAUDE.md:1: .claude/CLAUDE.md is a symlink to 'AGENTS.md': the target must be exactly ../AGENTS.md"],
            []
        },
        // Both spellings of the project file at one level: Claude Code loads both (its load order is the entry closure, then the project
        // file, then the rules, ruling of the maintainer 2026-10-27, #947), so both are pair files and the wrong one is a finding of
        // its own while the other stands clean.
        {
            ["AGENTS.md=# Agents\n", ".claude/CLAUDE.md=# Claude\n"],
            ["CLAUDE.md=AGENTS.md"],
            [],
            ["SYD0001 .claude/CLAUDE.md:1: .claude/CLAUDE.md and AGENTS.md are both instruction files: Claude Code reads only .claude/CLAUDE.md, opencode only AGENTS.md"],
            []
        },
    };

    [Theory]
    [MemberData(nameof(ProjectFileFixtures))]
    public async Task AProjectFileOfAClaudeDirectoryPairsWithTheAgentsFileAboveItAsync(
        IEnumerable<string> files,
        IEnumerable<string> links,
        IEnumerable<string> gitlinks,
        IEnumerable<string> messages,
        IEnumerable<string> signalPaths)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([.. files], [.. links], gitlinks: [.. gitlinks]);

        outcome.AssertMessages(messages);
        Assert.Equal(signalPaths, AloneSignalPaths(outcome), StringComparer.Ordinal);
    }
}
