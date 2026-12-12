using System.Text.Json.Nodes;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Verdicts;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;
using static Sy11a.Lint.SmallTests.ProfileReportInputs;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The verdict pass of <see cref="ProfileReportBuilder"/> in-process: the compilations come from a hand-written Csc
/// command line over a source file in a temporary directory, the way the build logger's record carries them.
/// </summary>
public sealed class ProfileVerdictReportTests : IAsyncLifetime
{
    private const string LegacyPath = "App/Legacy.cs";
    private const string SqlMessage = "Review SQL queries for security vulnerabilities";
    private const string NoWarnMessage = "A warning is switched off in a build file";
    private const string FirstId = "M:App.Legacy.First~System.Int32";
    private const string WrongHash = "sha256:0000000000000000000000000000000000000000000000000000000000000000";

    // Line 5 is First, line 10 is Second; the finding column 18 is the method name.
    private const string LegacySource = """
        namespace App;

        internal sealed class Legacy
        {
            internal int First()
            {
                return 1;
            }

            internal int Second()
            {
                return 2;
            }
        }
        """;

    private static readonly WorkspaceTool _lint = new("sy11a-lint", "check", 3);

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-verdictreport-").FullName;
    private VerdictCompilations _compilations = null!;

    public async ValueTask InitializeAsync()
    {
        string legacy = Path.Combine(_root, "App", "Legacy.cs");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
        await File.WriteAllTextAsync(legacy, LegacySource, TestContext.Current.CancellationToken);
        string runtime = typeof(object).Assembly.Location;
        string systemRuntime = Path.Combine(Path.GetDirectoryName(runtime)!, "System.Runtime.dll");
        string commandLine = $"dotnet exec /sdk/Roslyn/bincore/csc.dll /noconfig /target:library /out:{_root}/obj/App.dll /reference:{runtime} /reference:{systemRuntime} {legacy}";
        BuildEvidence evidence = EvidenceBuilder.Record(
        [
            EvidenceBuilder.Project(
                Path.Combine(_root, "App", "App.csproj"),
                "net10.0",
                [EvidenceBuilder.Csc("/sdk/Roslyn/bincore/csc.dll", commandLine)],
                new Dictionary<string, string>(StringComparer.Ordinal) { ["MSBuildProjectDirectory"] = Path.Combine(_root, "App") }),
        ]);
        List<ProfileProblem> problems = [];

        _compilations = await ProfileCompilations.BuildAsync(evidence, _root, problems, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
    }

    public ValueTask DisposeAsync()
    {
        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public void Compilations_ResolveAFindingLocationToItsMemberKey()
    {
        SymbolKey? key = _compilations.KeyAt(LegacyPath, 5, 18, ["App"]);

        Assert.NotNull(key);
        Assert.Equal(FirstId, key.Symbol);
        Assert.Matches("^sha256:[0-9a-f]{64}$", key.BodyHash);
        Assert.Equal("M:App.Legacy.Second~System.Int32", _compilations.KeyAt(LegacyPath, 10, 18, ["App"])!.Symbol);
        Assert.Null(_compilations.KeyAt("App/Unknown.cs", 5, 18, ["App"]));
        Assert.Null(_compilations.KeyAt(LegacyPath, 999, 1, ["App"]));
    }

    [Fact]
    public void AFailingFindingCoveredByAValidVerdict_MovesToAcceptedAndTheRunIsClean()
    {
        VerdictEntry verdict = ApprovedForFirst("CA2100");

        ProfileReport report = Build(OnlyFirstChanged(), Pass(verdict), Finding("CA2100", LegacyPath, 5), Finding("CA2100", LegacyPath, 10));

        AssertClean(report);
        ProfileAcceptedFinding accepted = Assert.Single(report.Accepted!);
        Assert.Equal(("the vendor forces it", "2026-10-17"), (accepted.Reason, accepted.Approved));
        Assert.Equal(("CA2100", LegacyPath, 5), (accepted.Finding.RuleId, accepted.Finding.Path, accepted.Finding.StartLine));
        Assert.Null(report.ExpiredVerdicts);
    }

    // 0006 step 4: verdicts are looked up for failing findings only. CA1822 has warn effect in the shipped policy, so its
    // finding is a warning, a still-valid verdict for it accepts nothing, and the warning carries no symbol or body hash.
    // The verdict is listed as expired with the reason that the rule warns, so it cannot go stale unseen (#512 item 4).
    [Fact]
    public void AWarnFindingCoveredByAValidVerdict_StaysAWarningAndTheVerdictAcceptsNothing()
    {
        VerdictEntry verdict = ApprovedForFirst("CA1822");

        ProfileReport report = Build(OnlyFirstChanged(), Pass(verdict), Finding("CA1822", LegacyPath, 5));

        AssertClean(report);
        Assert.Null(report.Accepted);
        Assert.Equal(
            [new ProfileExpiredVerdict("CA1822", FirstId, "rule warns in profile mode", "the vendor forces it", "2026-10-17")],
            report.ExpiredVerdicts);
        ProfileFinding warning = Assert.Single(report.Warnings!);
        Assert.Equal(("CA1822", 5, "quality", "warn"), (warning.RuleId, warning.StartLine, warning.Kind, warning.Effect));
        Assert.Null(warning.Symbol);
        Assert.Null(warning.BodyHash);
    }

    // The listing does not wait for a finding: a warn rule's verdict is listed once, in file order between the others,
    // whether its symbol is still there or gone, and a block rule's verdict keeps its own state.
    [Fact]
    public void AVerdictForAWarnRule_IsListedOnceInFileOrder_WithoutAFinding_AndABlockRulesVerdictKeepsItsState()
    {
        VerdictEntry blockGone = VerdictSource.Entry("CA2100", "M:App.Legacy.Nope", WrongHash, "block reason", "2026-03-04");
        VerdictEntry warnGone = VerdictSource.Entry("CA1822", "M:App.Legacy.Nope", WrongHash, "warn gone", "2026-01-02");
        VerdictEntry warnValid = ApprovedForFirst("CA1822");

        ProfileReport report = Build(OnlyFirstChanged(), Pass(blockGone, warnGone, warnValid));

        Assert.Equal(
            [
                new ProfileExpiredVerdict("CA2100", "M:App.Legacy.Nope", "gone", "block reason", "2026-03-04"),
                new ProfileExpiredVerdict("CA1822", "M:App.Legacy.Nope", "rule warns in profile mode", "warn gone", "2026-01-02"),
                new ProfileExpiredVerdict("CA1822", FirstId, "rule warns in profile mode", "the vendor forces it", "2026-10-17"),
            ],
            report.ExpiredVerdicts);
        AssertClean(report);
    }

    [Fact]
    public void ABlockAndAWarnFindingUnderOneVerdictPass_OnlyTheBlockOneIsResolved()
    {
        ProfileReport report = Build(OnlyFirstChanged(), Pass(), Finding("CA2100", LegacyPath, 5), Finding("CA1822", LegacyPath, 5));

        Assert.Equal(1, report.ExitCode);
        ProfileFinding failing = Assert.Single(report.Failing);
        Assert.Equal<(string, string?)>(("CA2100", FirstId), (failing.RuleId, failing.Symbol));
        ProfileFinding warning = Assert.Single(report.Warnings!);
        Assert.Equal<(string, string?)>(("CA1822", null), (warning.RuleId, warning.Symbol));
    }

    [Fact]
    public void ANearbyFindingAndABypass_AreLeftUntouchedByTheVerdictPass()
    {
        VerdictEntry verdict = VerdictSource.Entry("CA2100", FirstId, KeyOfFirst().BodyHash);
        Finding nearby = Finding("CA2100", LegacyPath, 10);
        Finding bypass = Finding("SY-NOWARN", "App/App.csproj", 7);

        ProfileReport report = Build(OnlyFirstChanged(), Pass(verdict), Finding("CA2100", LegacyPath, 5), nearby, bypass);

        ProfileFinding kept = Assert.Single(report.Nearby);
        Assert.Equal(10, kept.StartLine);
        Assert.Null(kept.Symbol);
        Assert.Null(kept.BodyHash);
        ProfileBypass kept2 = Assert.Single(report.Bypasses);
        Assert.Equal(("SY-NOWARN", "App/App.csproj", 7), (kept2.RuleId, kept2.Path, kept2.Line));
        Assert.Equal(["App/Legacy.cs"], kept2.CoversChangedFiles);
        Assert.Empty(report.Failing);
        _ = Assert.Single(report.Accepted!);
    }

    [Fact]
    public void AVerdictForAnotherRule_DoesNotCoverTheFinding()
    {
        VerdictEntry verdict = VerdictSource.Entry("CA1001", FirstId, KeyOfFirst().BodyHash);

        ProfileReport report = Build(OnlyFirstChanged(), Pass(verdict), Finding("CA2100", LegacyPath, 5));

        Assert.Equal(1, report.ExitCode);
        Assert.Null(report.Accepted);
        _ = Assert.Single(report.Failing);
        Assert.Null(report.ExpiredVerdicts);
    }

    [Fact]
    public void AFailingFindingWithNoVerdict_GetsItsSymbolAndBodyHash()
    {
        ProfileReport report = Build(OnlyFirstChanged(), Pass(), Finding("CA2100", LegacyPath, 5));

        AssertFindings(report);
        ProfileFinding failing = Assert.Single(report.Failing);
        Assert.Equal(KeyOfFirst(), new SymbolKey(failing.Symbol!, failing.BodyHash!));
        Assert.Null(report.Accepted);
        Assert.Null(report.ExpiredVerdicts);
    }

    [Fact]
    public void AFailingFindingInANonCSharpFile_GetsNoSymbol()
    {
        WorkingTreeChange change = WholeFile("App/App.csproj");

        ProfileReport report = Build(change, Pass(), Finding("SY-NOWARN", "App/App.csproj", 7));

        ProfileFinding failing = Assert.Single(report.Failing);
        Assert.Null(failing.Symbol);
        Assert.Null(failing.BodyHash);
    }

    [Fact]
    public void ExpiredVerdicts_AreListedInFileOrderWithTheirStateAndCoverNothing()
    {
        VerdictEntry changed = VerdictSource.Entry("CA2100", FirstId, WrongHash, "old reason", "2026-01-02");
        VerdictEntry gone = VerdictSource.Entry("CA2100", "M:App.Legacy.Nope", KeyOfFirst().BodyHash, "gone reason", "2026-03-04");

        ProfileReport report = Build(OnlyFirstChanged(), Pass(changed, gone), Finding("CA2100", LegacyPath, 5));

        Assert.Equal(1, report.ExitCode);
        Assert.Null(report.Accepted);
        ProfileFinding failing = Assert.Single(report.Failing);
        Assert.Equal(FirstId, failing.Symbol);
        Assert.Equal(
            [
                new ProfileExpiredVerdict("CA2100", FirstId, "changed", "old reason", "2026-01-02"),
                new ProfileExpiredVerdict("CA2100", "M:App.Legacy.Nope", "gone", "gone reason", "2026-03-04"),
            ],
            report.ExpiredVerdicts);
    }

    [Fact]
    public void AnExpiredVerdictDoesNotFailTheRunByItself()
    {
        VerdictEntry gone = VerdictSource.Entry("CA2100", "M:App.Legacy.Nope", WrongHash);

        ProfileReport report = Build(OnlyFirstChanged(), Pass(gone));

        Assert.Equal("clean", report.Status);
        Assert.Equal(0, report.ExitCode);
        _ = Assert.Single(report.ExpiredVerdicts!);
    }

    [Fact]
    public void AProblemStillWinsOverAnAcceptedFinding()
    {
        VerdictEntry verdict = VerdictSource.Entry("CA2100", FirstId, KeyOfFirst().BodyHash);
        Finding[] findings = [Finding("CA2100", LegacyPath, 5)];
        CheckReport check = new(CheckStatus.Findings, 1, [], findings, [new ToolProblem("SY-X", "boom")], []);

        ProfileReport report = ProfileReportBuilder.Build(check, OnlyFirstChanged(), _root, "0.0.0", "2026-01-01T00:00:00Z", Pass(verdict));

        AssertError(report);
        _ = Assert.Single(report.Accepted!);
    }

    [Fact]
    public async Task WithoutAVerdictPass_TheReportIsUnchangedAndItsJsonHasNoVerdictKeysAsync()
    {
        Finding[] findings = [Finding("CA2100", LegacyPath, 5), Finding("CA2100", LegacyPath, 10), Finding("SY-NOWARN", "App/App.csproj", 7)];
        CheckReport check = new(CheckStatus.Findings, 3, [], findings, [], []);
        ProfileReport report = ProfileReportBuilder.Build(check, OnlyFirstChanged(), _root, "0.0.0", "2026-01-01T00:00:00Z", verdicts: null);
        ProfileReport legacyShape = new(
            1, "findings", 1, "main", Sha, 1, "0.0.0", "2026-01-01T00:00:00Z",
            [new ProfileFinding("CA2100", "error", SqlMessage, LegacyPath, 5, 18, 5, 23)],
            [new ProfileFinding("CA2100", "error", SqlMessage, LegacyPath, 10, 18, 10, 23)],
            [new ProfileBypass("SY-NOWARN", NoWarnMessage, "App/App.csproj", 7, [LegacyPath])],
            [],
            0);

        string actual = await WriteAndReadAsync(report);

        Assert.Equal(await WriteAndReadAsync(legacyShape), actual);
        JsonObject root = JsonNode.Parse(actual)!.AsObject();
        foreach (string key in new[] { "accepted", "expiredVerdicts", "tool", "warnings", "sandbox", "notes" })
        {
            Assert.False(root.ContainsKey(key), key);
        }

        JsonObject failing = root["failing"]!.AsArray()[0]!.AsObject();
        foreach (string key in new[] { "symbol", "bodyHash", "kind", "effect" })
        {
            Assert.False(failing.ContainsKey(key), key);
        }
    }

    [Fact]
    public async Task WithAVerdictPass_TheJsonCarriesSymbolBodyHashAcceptedAndExpiredVerdictsAsync()
    {
        VerdictEntry accepted = VerdictSource.Entry("CA2100", "M:App.Legacy.Second~System.Int32", _compilations.KeyAt(LegacyPath, 10, 18, ["App"])!.BodyHash, "kept", "2026-10-17");
        VerdictEntry expired = VerdictSource.Entry("CA2100", "M:App.Legacy.Nope", WrongHash, "dropped", "2026-10-16");
        WorkingTreeChange change = WholeFile(LegacyPath);

        ProfileReport report = Build(change, Pass(accepted, expired), Finding("CA2100", LegacyPath, 5), Finding("CA2100", LegacyPath, 10));

        JsonObject root = JsonNode.Parse(await WriteAndReadAsync(report))!.AsObject();
        JsonObject failing = root["failing"]!.AsArray().Single()!.AsObject();
        Assert.Equal(FirstId, (string?)failing["symbol"]);
        Assert.Matches("^sha256:[0-9a-f]{64}$", (string?)failing["bodyHash"]);
        JsonObject acceptedNode = root["accepted"]!.AsArray().Single()!.AsObject();
        Assert.Equal("kept", (string?)acceptedNode["reason"]);
        Assert.Equal("2026-10-17", (string?)acceptedNode["approved"]);
        Assert.Equal(10, (int?)acceptedNode["finding"]!["startLine"]);
        JsonObject expiredNode = root["expiredVerdicts"]!.AsArray().Single()!.AsObject();
        Assert.Equal(("CA2100", "M:App.Legacy.Nope", "gone", "dropped", "2026-10-16"), ((string?)expiredNode["rule"], (string?)expiredNode["symbol"], (string?)expiredNode["state"], (string?)expiredNode["reason"], (string?)expiredNode["approved"]));
    }

    [Fact]
    public void RenderMarkdown_ListsAcceptedAndExpiredSectionsAndCountsOnlyWhenNonEmpty()
    {
        VerdictEntry accepted = ApprovedForFirst("CA2100");
        VerdictEntry expired = VerdictSource.Entry("CA1001", "M:App.Legacy.Nope", WrongHash, "old", "2026-01-02");
        ProfileReport with = Build(OnlyFirstChanged(), Pass(accepted, expired), Finding("CA2100", LegacyPath, 5));
        ProfileReport without = Build(OnlyFirstChanged(), verdicts: null, Finding("CA2100", LegacyPath, 5));

        string markdown = WorkspaceReportWriter.RenderMarkdown(with, _lint);
        string plain = WorkspaceReportWriter.RenderMarkdown(without, _lint);

        Assert.Contains(", 1 accepted, 1 expired verdict", markdown, StringComparison.Ordinal);
        Assert.Contains("\n## Accepted by verdict\n- App/Legacy.cs:5 CA2100 " + SqlMessage + " — verdict 2026-10-17: the vendor forces it\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\n## Expired verdicts\n- CA1001 M:App.Legacy.Nope: gone (approved 2026-01-02: old)\n", markdown, StringComparison.Ordinal);
        foreach (string absent in new[] { "accepted", "Accepted by verdict", "Expired verdicts", "expired verdict" })
        {
            Assert.DoesNotContain(absent, plain, StringComparison.Ordinal);
        }
    }

    private static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private SymbolKey KeyOfFirst() => _compilations.KeyAt(LegacyPath, 5, 18, ["App"])!;

    // A still-valid verdict for `rule` on First, with the reason and date the reports print.
    private VerdictEntry ApprovedForFirst(string rule) => VerdictSource.Entry(rule, FirstId, KeyOfFirst().BodyHash, "the vendor forces it", "2026-10-17");

    private ProfileVerdictPass Pass(params VerdictEntry[] entries)
        => new(_compilations, VerdictCheck.CheckAll(entries, _compilations.All, static _ => true));

    private ProfileReport Build(WorkingTreeChange change, ProfileVerdictPass? verdicts, params Finding[] findings)
        => ProfileReportBuilder.Build(CheckOf(findings), change, _root, "0.0.0", "2026-01-01T00:00:00Z", verdicts);

    private static WorkingTreeChange OnlyFirstChanged() => Lines(LegacyPath, 5, 5);

    // Each rule gets its own message, so a row never pairs CA2100 with the text of another rule (#512 item 2).
    private static Finding Finding(string rule, string path, int line)
        => ProfileReportInputs.Finding(rule, path, line, 18, 23, ["App"]) with { Message = MessageOf(rule) };

    private static string MessageOf(string rule)
    {
        return rule switch
        {
            "CA2100" => SqlMessage,
            "SY-NOWARN" => NoWarnMessage,
            _ => "Member can be static",
        };
    }

    private static async Task<string> WriteAndReadAsync(ProfileReport report)
    {
        string workspace = Directory.CreateTempSubdirectory("sy11a-verdictreport-ws-").FullName;
        try
        {
            string path = WorkspaceReportWriter.Write(workspace, report, "md", _lint);
            return NormalizeNewlines(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }
}
