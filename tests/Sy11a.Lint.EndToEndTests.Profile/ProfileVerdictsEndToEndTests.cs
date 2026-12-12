using System.Text.Json.Nodes;
using static Sy11a.Lint.Tests.InjectRepoOps;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// Case 0006 S-7 against the real <c>sy11a-lint check --changed --workspace</c>: verdicts accept, expire and round-trip
/// through the report, and the gate never writes the operator's files. One shared git repository (App -> Lib), reset
/// between tests. A verdict covers a failing finding only, so the rule here is RS0030 from a workspace BannedSymbols.txt
/// (block effect); CA1822 warns in the shipped policy (0006 step 4) and is never a verdict's to accept.
/// </summary>
public sealed class ProfileVerdictsEndToEndTests : IClassFixture<ProfileRepoFixture>, IAsyncLifetime
{
    private const string Legacy = "App/Legacy.cs";
    private const string Rule = "RS0030";
    private const string AddedMethod = "    internal void Added() => System.Console.WriteLine(\"4\");";
    private const string BannedConsole = "M:System.Console.WriteLine(System.String);use the logger\n";

    private readonly ProfileRepoFixture _repo;

    public ProfileVerdictsEndToEndTests(ProfileRepoFixture repo)
        => _repo = repo;

    private string VerdictsPath => Path.Combine(_repo.Workspace, "verdicts.yaml");

    private string ProposedPath => Path.Combine(_repo.Workspace, "verdicts.proposed.yaml");

    private string BannedSymbolsPath => Path.Combine(_repo.Workspace, "BannedSymbols.txt");

    public async ValueTask InitializeAsync()
    {
        await _repo.ResetAsync();
        File.Delete(VerdictsPath);
        File.Delete(ProposedPath);
        File.Delete(BannedSymbolsPath);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task AFindingsSymbolAndBodyHashCopiedIntoVerdicts_AcceptItOnTheNextRunAndExpireWhenTheBodyChangesAsync()
    {
        await PrepareBaseAsync(_repo, BareProps);
        await File.WriteAllTextAsync(BannedSymbolsPath, BannedConsole, TestContext.Current.CancellationToken);
        int line = AddMethodAtEnd(Legacy, AddedMethod);

        ProfileRun first = await _repo.CheckAsync();

        first.AssertExit(1);
        JsonNode failing = Assert.Single(first.Failing, f => ProfileRun.RuleOf(f) is Rule && ProfileRun.LineOf(f) == line);
        string symbol = (string)failing["symbol"]!;
        string bodyHash = (string)failing["bodyHash"]!;
        Assert.Equal("M:App.Legacy.Added", symbol);
        Assert.Matches("^sha256:[0-9a-f]{64}$", bodyHash);
        Assert.Null(first.Report["accepted"]);
        Assert.Null(first.Report["expiredVerdicts"]);

        string verdicts = VerdictsYaml((Rule, symbol, bodyHash, "the vendor API forces an instance call", "2026-10-17"));
        await File.WriteAllTextAsync(VerdictsPath, verdicts, TestContext.Current.CancellationToken);
        ProfileRun accepted = await _repo.CheckAsync();

        accepted.AssertExit(0);
        Assert.Equal("clean", accepted.Status);
        Assert.Empty(accepted.Failing);
        JsonNode acceptedFinding = Assert.Single(accepted.Report["accepted"]!.AsArray())!;
        Assert.Equal("the vendor API forces an instance call", (string)acceptedFinding["reason"]!);
        Assert.Equal("2026-10-17", (string)acceptedFinding["approved"]!);
        Assert.Equal((Rule, Legacy, line), ((string)acceptedFinding["finding"]!["ruleId"]!, (string)acceptedFinding["finding"]!["path"]!, (int)acceptedFinding["finding"]!["startLine"]!));
        Assert.Null(accepted.Report["expiredVerdicts"]);
        Assert.Contains("## Accepted by verdict", accepted.Run.Stdout, StringComparison.Ordinal);
        await AssertOperatorFilesUntouchedAsync(verdicts);

        EditLine(Legacy, "WriteLine(\"4\")", "WriteLine(\"5\")");
        ProfileRun changed = await _repo.CheckAsync();

        changed.AssertExit(1);
        Assert.Null(changed.Report["accepted"]);
        JsonNode expired = Assert.Single(changed.Report["expiredVerdicts"]!.AsArray())!;
        Assert.Equal((Rule, symbol, "changed"), ((string)expired["rule"]!, (string)expired["symbol"]!, (string)expired["state"]!));
        JsonNode failsAgain = Assert.Single(changed.Failing, f => ProfileRun.RuleOf(f) is Rule && ProfileRun.LineOf(f) == line);
        Assert.Equal(symbol, (string)failsAgain["symbol"]!);
        Assert.NotEqual(bodyHash, (string)failsAgain["bodyHash"]!, StringComparer.Ordinal);
        Assert.Contains("## Expired verdicts", changed.Run.Stdout, StringComparison.Ordinal);
        await AssertOperatorFilesUntouchedAsync(verdicts);
    }

    [Fact]
    public async Task EveryVerdictIsCheckedEvenInAProjectWithNoChangedFile_ChangedAndGoneAreListedAsExpiredAsync()
    {
        EditLine(Legacy, "// the second legacy method", "// the second legacy method, edited");
        string verdicts = VerdictsYaml(
            (Rule, "M:Fixture.Core.Calculator.Add(System.Int32,System.Int32)~System.Int32", "sha256:0000000000000000000000000000000000000000000000000000000000000000", "Lib is untouched", "2026-10-17"),
            (Rule, "M:App.Nope.Missing", "sha256:1111111111111111111111111111111111111111111111111111111111111111", "this symbol never existed", "2026-10-16"),
            ("SYA0107", "M:App.AlsoGone.Thing", "sha256:2222222222222222222222222222222222222222222222222222222222222222", "an arch-owned verdict", "2026-10-15"));
        await File.WriteAllTextAsync(VerdictsPath, verdicts, TestContext.Current.CancellationToken);

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Equal("clean", run.Status);
        JsonNode[] expired = [.. run.Report["expiredVerdicts"]!.AsArray().Select(n => n!)];
        Assert.Equal(
            [
                (Rule, "M:Fixture.Core.Calculator.Add(System.Int32,System.Int32)~System.Int32", "changed"),
                (Rule, "M:App.Nope.Missing", "gone"),
            ],
            expired.Select(e => ((string)e["rule"]!, (string)e["symbol"]!, (string)e["state"]!)));
        Assert.DoesNotContain("SYA0107", run.Report.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SYA0107", run.Run.Stdout, StringComparison.Ordinal);
        await AssertOperatorFilesUntouchedAsync(verdicts);
    }

    [Fact]
    public async Task AnArchOwnedVerdictAlone_IsNeverListedByLintEvenWhenItsSymbolIsGoneAsync()
    {
        EditLine(Legacy, "// the second legacy method", "// the second legacy method, edited");
        string verdicts = VerdictsYaml(("SYA0107", "M:App.Gone.Thing", "sha256:2222222222222222222222222222222222222222222222222222222222222222", "an arch-owned verdict", "2026-10-15"));
        await File.WriteAllTextAsync(VerdictsPath, verdicts, TestContext.Current.CancellationToken);

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Null(run.Report["expiredVerdicts"]);
        Assert.Null(run.Report["accepted"]);
        Assert.DoesNotContain("Expired verdicts", run.Run.Stdout, StringComparison.Ordinal);
        await AssertOperatorFilesUntouchedAsync(verdicts);
    }

    [Fact]
    public async Task AMalformedVerdictsFile_IsExitTwoWithAWorkspaceProblemAndNoBuildAsync()
    {
        EditLine(Legacy, "// the second legacy method", "// the second legacy method, edited");
        foreach (string output in new[] { "App/obj", "App/bin", "Lib/obj", "Lib/bin" })
        {
            if (Directory.Exists(_repo.FullPath(output)))
            {
                Directory.Delete(_repo.FullPath(output), recursive: true);
            }
        }

        const string Malformed = "verdicts:\n  - rule: CA1822\n    symbol: M:App.Legacy.First\n";
        await File.WriteAllTextAsync(VerdictsPath, Malformed, TestContext.Current.CancellationToken);

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(2);
        Assert.Equal("error", run.Status);
        JsonNode problem = Assert.Single(run.Problems, p => (string)p["id"]! is "SY-WORKSPACE");
        Assert.Contains("verdicts.yaml", (string)problem["message"]!, StringComparison.Ordinal);
        Assert.Contains("entry 1", (string)problem["message"]!, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_repo.FullPath("App/obj")), "the build ran: App/obj exists." + Environment.NewLine + run.Describe());
        Assert.False(Directory.Exists(_repo.FullPath("Lib/obj")), "the build ran: Lib/obj exists." + Environment.NewLine + run.Describe());
        await AssertOperatorFilesUntouchedAsync(Malformed);
    }

    private async Task AssertOperatorFilesUntouchedAsync(string expectedVerdicts)
    {
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(expectedVerdicts), await File.ReadAllBytesAsync(VerdictsPath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(ProposedPath), "the gate created verdicts.proposed.yaml.");
    }

    private static string VerdictsYaml(params (string Rule, string Symbol, string BodyHash, string Reason, string Approved)[] entries)
    {
        List<string> lines = ["verdicts:"];
        foreach ((string rule, string symbol, string bodyHash, string reason, string approved) in entries)
        {
            lines.Add($"  - rule: {rule}");
            lines.Add($"    symbol: \"{symbol}\"");
            lines.Add($"    bodyHash: \"{bodyHash}\"");
            lines.Add($"    reason: \"{reason}\"");
            lines.Add($"    approved: {approved}");
        }

        return string.Join('\n', lines) + "\n";
    }

    private void EditLine(string relativePath, string oldText, string newText)
    {
        string[] lines = _repo.ReadLines(relativePath);
        int index = Array.FindIndex(lines, l => l.Contains(oldText, StringComparison.Ordinal));
        Assert.True(index >= 0, $"'{oldText}' is not in {relativePath}.");
        lines[index] = lines[index].Replace(oldText, newText, StringComparison.Ordinal);
        _repo.WriteLines(relativePath, lines);
    }

    // Adds the method before the class's closing brace and returns its 1-based line.
    private int AddMethodAtEnd(string relativePath, string method)
    {
        List<string> lines = [.. _repo.ReadLines(relativePath)];
        int closing = lines.FindLastIndex(l => l is "}");
        lines.InsertRange(closing, [string.Empty, method]);
        _repo.WriteLines(relativePath, lines);
        return closing + 2;
    }
}
