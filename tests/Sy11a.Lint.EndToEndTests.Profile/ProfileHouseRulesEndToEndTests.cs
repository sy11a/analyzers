using System.Text.Json.Nodes;
using static Sy11a.Lint.Tests.InjectRepoOps;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// The workspace BannedSymbols.txt as house rules in the real <c>sy11a-lint check --changed --workspace</c> (0006 step 7,
/// R-070): a banned call is reported with the rule's message, a bad file is a workspace error, a copy replaced before the
/// compile is a trust error, and the sandbox's read-only bind refuses a write to the copy. The repository is the shared App -> Lib
/// fixture, reset between tests.
/// </summary>
public sealed class ProfileHouseRulesEndToEndTests : IClassFixture<ProfileRepoFixture>, IAsyncLifetime
{
    private const string Message = "use the logger";

    private const string BannedConsole = "M:System.Console.WriteLine(System.String);" + Message + "\n";

    private const string TalkClass = "using System;\n\nnamespace App;\n\ninternal static class Talk\n{\n    internal static void Say() => Console.WriteLine(\"hi\");\n}\n";

    private readonly ProfileRepoFixture _repo;

    public ProfileHouseRulesEndToEndTests(ProfileRepoFixture repo)
        => _repo = repo;

    private string WorkspaceFile => Path.Combine(_repo.Workspace, "BannedSymbols.txt");

    private string VerdictsPath => Path.Combine(_repo.Workspace, "verdicts.yaml");

    public async ValueTask InitializeAsync()
    {
        await _repo.ResetAsync();
        CleanWorkspace(_repo);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task ArrangeTalkWithHouseRulesAsync(string bannedSymbols, params (string Path, string Content)[] baseFiles)
    {
        await PrepareBaseAsync(_repo, BareProps, baseFiles);
        await File.WriteAllTextAsync(WorkspaceFile, bannedSymbols, TestContext.Current.CancellationToken);
        _repo.Write("App/Talk.cs", TalkClass);
    }

    private static bool IsBanned(JsonNode finding) => ProfileRun.RuleOf(finding) is "RS0030";

    [Fact]
    public async Task ABannedCallOnAChangedLine_FailsWithTheRulesMessageAsync()
    {
        await ArrangeTalkWithHouseRulesAsync(BannedConsole);

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(1);
        JsonNode banned = Assert.Single(run.Failing, f => IsBanned(f) && ProfileRun.PathOf(f) is "App/Talk.cs");
        Assert.Equal(7, ProfileRun.LineOf(banned));
        Assert.Contains(Message, banned.ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(run.Problems);
    }

    [Fact]
    public async Task ABannedCallOnAnUnchangedLine_IsNearbyAndDoesNotFailAsync()
    {
        string legacy = _repo.Read(Legacy).Replace("return 2;", "System.Console.WriteLine(\"two\");\n        return 2;", StringComparison.Ordinal);
        await PrepareBaseAsync(_repo, BareProps, (Legacy, legacy));
        await File.WriteAllTextAsync(WorkspaceFile, BannedConsole, TestContext.Current.CancellationToken);
        _repo.Write(Legacy, legacy.Replace("// the third legacy method", "// the third legacy method, edited", StringComparison.Ordinal));

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Equal("clean", run.Status);
        Assert.DoesNotContain(run.Failing, f => IsBanned(f));
        Assert.Contains(run.Nearby, f => IsBanned(f) && ProfileRun.PathOf(f) is Legacy);
    }

    [Fact]
    public async Task WithoutAWorkspaceFile_ThereAreNoHouseRulesAsync()
    {
        await PrepareBaseAsync(_repo, BareProps);
        _repo.Write("App/Talk.cs", TalkClass);

        ProfileRun run = await _repo.CheckAsync();

        Assert.DoesNotContain(run.Failing.Concat(run.Nearby), f => IsBanned(f));
        Assert.Empty(run.Problems);
    }

    [Fact]
    public async Task ALineWithoutAMessage_IsExitTwoSyWorkspaceNamingTheLineAsync()
    {
        await ArrangeTalkWithHouseRulesAsync("// house rules\n" + BannedConsole + "M:System.Console.Write(System.String)\n");

        ProfileRun run = await _repo.CheckAsync();

        run.AssertErrorWithProblem("SY-WORKSPACE", "BannedSymbols.txt line 3");
        Assert.Empty(run.Failing);
    }

    [Fact]
    public async Task AVerdictAcceptsABannedCallFindingAsync()
    {
        // #864: this first run is not shared with ABannedCallOnAChangedLine_FailsWithTheRulesMessageAsync. The second run needs
        // the arranged tree, so a shared run would give two paths (arrange again or not, by which test ran first); one more
        // check keeps one deterministic path.
        await ArrangeTalkWithHouseRulesAsync(BannedConsole);
        ProfileRun first = await _repo.CheckAsync();

        JsonNode banned = Assert.Single(first.Failing, f => IsBanned(f));
        string verdicts = string.Join('\n',
            "verdicts:",
            "  - rule: RS0030",
            $"    symbol: \"{(string)banned["symbol"]!}\"",
            $"    bodyHash: \"{(string)banned["bodyHash"]!}\"",
            "    reason: \"console output is the product here\"",
            "    approved: 2026-10-18") + "\n";
        await File.WriteAllTextAsync(VerdictsPath, verdicts, TestContext.Current.CancellationToken);

        ProfileRun accepted = await _repo.CheckAsync();

        Assert.DoesNotContain(accepted.Failing, f => IsBanned(f));
        JsonNode acceptedFinding = Assert.Single(accepted.Report["accepted"]!.AsArray(), n => IsBanned(n!["finding"]!))!;
        Assert.Equal("console output is the product here", (string)acceptedFinding["reason"]!);
        Assert.Empty(accepted.Problems);
    }

    // The swap the compile-time hash exists for (#478): App's build deletes the house-rules copy, writes another file in its place
    // before Csc reads it, and puts the validated bytes back after CoreCompile. Since decision 0009 the build runs in a sandbox
    // in which <tempRoot>/policy/ is read-only, so the very first step of the swap, the Delete, is refused by the file system
    // (MSB3061, "Read-only file system") and fails App's build. The run is exit 2 with SY-BUILD and SY-NOTBUILT; the swap never
    // happens, so there is nothing for SY-TRUST to report. (The compile-time hash stays as the second layer for platforms
    // without the sandbox.)
    [Fact]
    public async Task ACopyReplacedBeforeTheCompile_IsRefusedByTheReadOnlyPolicyFolderAndFailsTheBuildAsync()
    {
        const string swap = """
            <Project>
              <PropertyGroup>
                <HouseRulesBackup>$(BaseIntermediateOutputPath)house-rules.bak</HouseRulesBackup>
              </PropertyGroup>
              <Target Name="ReplaceHouseRules" AfterTargets="_Sy11aInjectFinal" BeforeTargets="CoreCompile" Condition="'$(MSBuildProjectName)' == 'App' and '$(Sy11aInjectBannedSymbols)' != ''">
                <Copy SourceFiles="$(Sy11aInjectBannedSymbols)" DestinationFiles="$(HouseRulesBackup)" />
                <Delete Files="$(Sy11aInjectBannedSymbols)" />
                <WriteLinesToFile File="$(Sy11aInjectBannedSymbols)" Overwrite="true" Lines="M:System.Console.WriteLine(System.String);swapped" />
              </Target>
              <Target Name="RestoreHouseRules" AfterTargets="CoreCompile" Condition="'$(MSBuildProjectName)' == 'App' and '$(Sy11aInjectBannedSymbols)' != ''">
                <Delete Files="$(Sy11aInjectBannedSymbols)" />
                <Copy SourceFiles="$(HouseRulesBackup)" DestinationFiles="$(Sy11aInjectBannedSymbols)" />
              </Target>
            </Project>
            """;
        await ArrangeTalkWithHouseRulesAsync(BannedConsole, ("Directory.Build.targets", swap));

        ProfileRun run = await _repo.CheckAsync();

        run.AssertErrorWithProblem("SY-BUILD", "Read-only file system");
        Assert.Contains(run.Problems, p => (string)p["id"]! is "SY-BUILD" && ((string)p["message"]!).Contains("MSB3061", StringComparison.Ordinal));
        Assert.Contains(run.Problems, p => (string)p["id"]! is "SY-NOTBUILT" && ((string)p["message"]!).StartsWith("App ", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Problems, p => (string)p["id"]! is "SY-TRUST");
    }

    // The sandbox's read-only bind refuses the write: MSBuild 18.12 WriteLinesToFile writes a temporary file next to the copy
    // to rename it over the copy, and the bind refuses that file (the copy's 0444 mode alone would not stop a rename, #1319).
    // The task fails with MSB3491, which fails App's build, so the run is exit 2 with SY-BUILD and SY-NOTBUILT, and the copy
    // is never reported as changed.
    [Fact]
    public async Task AnInPlaceWriteAfterTheCompile_IsRefusedByTheReadOnlyBindAndFailsTheBuildAsync()
    {
        const string swap = """
            <Project>
              <Target Name="SwapHouseRules" AfterTargets="CoreCompile" Condition="'$(Language)' == 'C#' and '$(Sy11aInjectBannedSymbols)' != ''">
                <WriteLinesToFile File="$(Sy11aInjectBannedSymbols)" Overwrite="true" Lines="M:System.Console.WriteLine(System.String);swapped" />
              </Target>
            </Project>
            """;
        await ArrangeTalkWithHouseRulesAsync(BannedConsole, ("Directory.Build.targets", swap));

        ProfileRun run = await _repo.CheckAsync();

        run.AssertErrorWithProblem("SY-BUILD", "MSB3491");
        // MSBuild 18.12 words the refusal by its temporary file ("Read-only file system : '<path>~'"), not "is denied":
        // the error code and the file it names carry the assertion.
        Assert.Contains(run.Problems, p => (string)p["id"]! is "SY-BUILD"
            && ((string)p["message"]!).Contains("MSB3491", StringComparison.Ordinal)
            && ((string)p["message"]!).Contains("BannedSymbols.txt", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Problems, p => (string)p["id"]! is "SY-TRUST");
    }

    // The same refused write, tolerated by the build (ContinueOnError): the house rules the gate validated stay in force,
    // so the banned call fails with the original rule's message, and the run has no problem at all.
    [Fact]
    public async Task ARefusedInPlaceWrite_LeavesTheValidatedHouseRulesInForceAsync()
    {
        const string swap = """
            <Project>
              <Target Name="SwapHouseRules" AfterTargets="_Sy11aInjectFinal" BeforeTargets="CoreCompile" Condition="'$(MSBuildProjectName)' == 'App' and '$(Sy11aInjectBannedSymbols)' != ''">
                <WriteLinesToFile File="$(Sy11aInjectBannedSymbols)" Overwrite="true" Lines="M:System.Console.WriteLine(System.String);swapped" ContinueOnError="true" />
                <WriteLinesToFile File="$(BaseIntermediateOutputPath)swap-result.txt" Overwrite="true" Lines="$(MSBuildLastTaskResult)" />
              </Target>
            </Project>
            """;
        await ArrangeTalkWithHouseRulesAsync(BannedConsole, ("Directory.Build.targets", swap));

        ProfileRun run = await _repo.CheckAsync();

        Assert.Equal("false", _repo.Read("App/obj/swap-result.txt").Trim(), ignoreCase: true);
        run.AssertExit(1);
        JsonNode banned = Assert.Single(run.Failing, f => IsBanned(f) && ProfileRun.PathOf(f) is "App/Talk.cs");
        Assert.Contains(Message, banned.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("swapped", banned.ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(run.Problems);
    }
}
