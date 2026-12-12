using System.Text.Json;

namespace Sy11a.Docs.Tests;

/// <summary>
/// <c>sy11a-docs check --full</c> end to end, in this process through the command line root (case 0009 R-001, R-002, R-004, R-005, R-010, S-1, S-3).
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class DocsCheckTests
{
    private const string BudgetFile = """{"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"claude": 49152}}}""";

    // The repository of the scenarios, with the tracked settings file when one is given.
    private static async Task<GitFixture> RepositoryAsync(string? settings = null)
    {
        GitFixture fixture = await GitFixture.CreateWithClaudePointerAsync();
        if (settings is not null)
        {
            await fixture.TrackAsync("sy11a-analyzers.json", settings);
        }

        return fixture;
    }

    private static string? Field(JsonElement element, string name) => element.GetProperty(name).GetString();

    // A relative report path whose first segment is unique to the test, so that its absence from the current directory means something.
    private static string UniqueRelativeOutput() => Path.Combine("reports-" + Guid.NewGuid().ToString("N"), "docs.sarif");

    // The tests do not own the current directory of the process: the run must not have resolved the relative path against it either.
    private static void AssertNothingInTheCurrentDirectory(string relativeOutput)
    {
        string candidate = Path.GetFullPath(relativeOutput);
        Assert.False(File.Exists(candidate), candidate);
        Assert.False(Directory.Exists(Path.GetDirectoryName(candidate)), candidate);
    }

    [Fact]
    public async Task ACleanRepositoryExitsZeroWithTheCleanStatusAndTheSarifPathAsync()
    {
        using GitFixture fixture = await RepositoryAsync();

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertExit(0);
        Assert.StartsWith("sy11a-docs: clean", run.Output, StringComparison.Ordinal);
        Assert.EndsWith(Environment.NewLine, run.Output, StringComparison.Ordinal);
        string sarifPath = run.DefaultSarifPath();
        Assert.True(Path.IsPathRooted(sarifPath));
        Assert.True(File.Exists(sarifPath));
        Assert.Equal(string.Empty, run.Error);
    }

    [Fact]
    public async Task TheSarifOfACleanRunIsThePlannedShapeAsync()
    {
        using GitFixture fixture = await RepositoryAsync();

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        using JsonDocument sarif = run.ReadSarif();
        Assert.Equal("2.1.0", sarif.RootElement.GetProperty("version").GetString());
        Assert.Equal("sy11a-docs", DocsRun.DriverName(sarif));
        JsonElement properties = DocsRun.Properties(sarif);
        Assert.Equal("clean", properties.GetProperty("sy11a.status").GetString());
        Assert.Equal(0, properties.GetProperty("sy11a.exitCode").GetInt32());
        Assert.Equal("full", properties.GetProperty("sy11a.mode").GetString());
        Assert.Equal(JsonValueKind.Array, properties.GetProperty("sy11a.advisory").ValueKind);
        Assert.Equal(0, properties.GetProperty("sy11a.advisory").GetArrayLength());
        Assert.Equal(JsonValueKind.Array, properties.GetProperty("sy11a.settings").ValueKind);
        Assert.Equal(0, properties.GetProperty("sy11a.settings").GetArrayLength());
        Assert.Empty(DocsRun.NotificationIds(sarif));
        // No rule produces a finding yet, so the report names no rule and holds no result.
        Assert.Equal(0, DocsRun.Rules(sarif).GetArrayLength());
        Assert.Equal(0, DocsRun.Results(sarif).GetArrayLength());
    }

    [Fact]
    public async Task S1_AWindowsCloneWithANineByteClaudeFileIsCleanAsync()
    {
        using GitFixture fixture = await RepositoryAsync();

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        Assert.Equal(9, new FileInfo(Path.Combine(fixture.Root, "CLAUDE.md")).Length);
        run.AssertExit(0);
    }

    [Fact]
    public async Task TheRootDefaultsToTheDirectoryTheCommandIsGivenAndMayBeASubdirectoryAsync()
    {
        using GitFixture fixture = await RepositoryAsync();
        await fixture.TrackAsync("docs/sub/page.md", "page");

        DocsRun run = await DocsRun.RunAsync("check", "--full", Path.Combine(fixture.Root, "docs", "sub"));

        run.AssertExit(0);
        string sarifPath = run.DefaultSarifPath();
        Assert.DoesNotContain(Path.Combine("docs", "sub"), sarifPath, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "docs", "sub", "artifacts")));
        Assert.True(File.Exists(sarifPath));
    }

    [Theory]
    [InlineData("reports/docs.sarif")]
    [InlineData("check.sarif")]
    public async Task ARelativeOutputIsRelativeToTheRootAsync(string output)
    {
        using GitFixture fixture = await RepositoryAsync();

        DocsRun run = await DocsRun.RunAsync("check", "--full", "--output", output, fixture.Root);

        run.AssertExit(0);
        string expected = Path.GetFullPath(Path.Combine(fixture.Root, output));
        Assert.Equal(expected, Path.GetFullPath(Assert.IsType<string>(run.SarifPath)));
        Assert.True(File.Exists(expected));
        fixture.AssertNoArtifacts();
    }

    [Fact]
    public async Task AnAbsoluteOutputIsUsedAsItIsAsync()
    {
        using GitFixture fixture = await RepositoryAsync();
        using TempDirectory elsewhere = new();
        string output = elsewhere.Combine("out", "docs.sarif");

        DocsRun run = await DocsRun.RunAsync("check", "--full", "-o", output, fixture.Root);

        run.AssertExit(0);
        Assert.Equal(output, run.SarifPath);
        using JsonDocument sarif = run.ReadSarif(output);
        Assert.Equal("sy11a-docs", DocsRun.DriverName(sarif));
    }

    [Fact]
    public async Task AnUntrackedSettingsFileIsNotReadAsync()
    {
        using GitFixture fixture = await RepositoryAsync();
        _ = fixture.Write("sy11a-analyzers.json", """{"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"claude": 70000}}}""");

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertExit(0);
        using JsonDocument sarif = run.ReadSarif();
        Assert.Equal(0, DocsRun.Properties(sarif).GetProperty("sy11a.settings").GetArrayLength());
    }

    [Fact]
    public async Task S3_ARaisedClaudeBudgetIsCleanAndPrintedInTheHeaderAndTheSarifAsync()
    {
        using GitFixture fixture = await RepositoryAsync(BudgetFile);

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertExit(0);
        string[] lines = run.Output.Split(Environment.NewLine);
        Assert.Equal("sy11a-docs: clean", lines[0]);
        Assert.Equal("- setting: session budget (claude) 32768 → 49152 bytes (sy11a-analyzers.json)", lines[1]);
        using JsonDocument sarif = run.ReadSarif();
        JsonElement setting = Assert.Single(DocsRun.Properties(sarif).GetProperty("sy11a.settings").EnumerateArray());
        Assert.Equal(
            ("docs.sessionBudgetBytes.claude", "32768", "49152", "65536"),
            (Field(setting, "key"), Field(setting, "default"), Field(setting, "value"), Field(setting, "ceiling")));
    }

    [Fact]
    public async Task S3_AClaudeBudgetPastTheCeilingExitsTwoWithSySettingsAsync()
    {
        using GitFixture fixture = await RepositoryAsync("""{"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"claude": 70000}}}""");

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertFailed("SY-SETTINGS", "docs.sessionBudgetBytes.claude");
        // A failure after the snapshot loaded knows the root of the repository: the SARIF is the default one under it.
        Assert.StartsWith(fixture.Root, run.DefaultSarifPath(), StringComparison.Ordinal);
        run.AssertErrorSarif("SY-SETTINGS");
    }

    [Theory]
    [InlineData("""{"docs": {}}""")]
    [InlineData("""{"schemaVersion": 1, "docs": {"unknownKey": true}}""")]
    [InlineData("""{"schemaVersion": 1, "docs": {"fileLimits": {"skill": {"lines": 501}}}}""")]
    [InlineData("""{"schemaVersion": 1, "docs": {"claudeMdForm": "both"}}""")]
    [InlineData("""{"schemaVersion": 1,""")]
    public async Task ABrokenTrackedSettingsFileExitsTwoWithSySettingsAsync(string settings)
    {
        using GitFixture fixture = await RepositoryAsync(settings);

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertFailed("SY-SETTINGS");
        using JsonDocument sarif = run.ReadSarif();
        Assert.Contains("SY-SETTINGS", DocsRun.NotificationIds(sarif), StringComparer.Ordinal);
    }

    [Fact]
    public async Task ATrackedSymlinkAsTheSettingsFileExitsTwoWithSySettingsAsync()
    {
        using GitFixture fixture = await RepositoryAsync();
        _ = await fixture.TrackAsAsync("120000", "sy11a-analyzers.json", "/etc/passwd");

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertFailed("SY-SETTINGS", "symbolic link");
    }

    [Fact]
    public async Task ADirectoryThatIsNoRepositoryExitsTwoWithSyGitAndWritesNothingAsync()
    {
        using TempDirectory directory = new();
        string readme = directory.WriteFile("README.md", "not a repository");

        DocsRun run = await DocsRun.RunAsync("check", "--full", directory.Path);

        // Issue #702: the root of the repository is unknown, so the run writes no default SARIF and creates nothing under the directory.
        run.AssertFailed("sy11a-docs: SY-GIT: ");
        run.AssertNoSarifForAnUnknownRoot();
        Assert.Equal([readme], Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact]
    public async Task AMissingRootExitsTwoWithSyGitAndIsStillMissingAfterTheRunAsync()
    {
        using TempDirectory parent = new();
        string missing = parent.Combine("missing");

        DocsRun run = await DocsRun.RunAsync("check", "--full", missing);

        run.AssertFailed("sy11a-docs: SY-GIT: ");
        run.AssertNoSarifForAnUnknownRoot();
        Assert.False(Directory.Exists(missing));
        Assert.Empty(Directory.GetFileSystemEntries(parent.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnknownRootWritesTheSarifToAnAbsoluteOutputAsync(bool missingRoot)
    {
        using TempDirectory directory = new();
        using TempDirectory elsewhere = new();
        string start = missingRoot ? directory.Combine("missing") : directory.Path;
        string output = elsewhere.Combine("out", "docs.sarif");

        DocsRun run = await DocsRun.RunAsync("check", "--full", "--output", output, start);

        run.AssertFailed("sy11a-docs: SY-GIT: ");
        Assert.Equal(output, run.SarifPath);
        run.AssertErrorSarif("SY-GIT");
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact]
    public async Task ADirectoryThatIsNoRepositoryWritesNoSarifForARelativeOutputAsync()
    {
        using TempDirectory directory = new();
        string readme = directory.WriteFile("README.md", "not a repository");
        string output = UniqueRelativeOutput();

        DocsRun run = await DocsRun.RunAsync("check", "--full", "--output", output, directory.Path);

        // A relative output has no root to be relative to: the run writes no SARIF and creates nothing under the directory.
        run.AssertFailed("sy11a-docs: SY-GIT: ");
        run.AssertNoSarifForAnUnknownRoot();
        Assert.Equal([readme], Directory.GetFileSystemEntries(directory.Path));
        AssertNothingInTheCurrentDirectory(output);
    }

    [Fact]
    public async Task AMissingRootWithARelativeOutputCreatesNothingAndStaysMissingAsync()
    {
        using TempDirectory parent = new();
        string missing = parent.Combine("missing");

        string output = UniqueRelativeOutput();

        DocsRun run = await DocsRun.RunAsync("check", "--full", "--output", output, missing);

        run.AssertFailed("sy11a-docs: SY-GIT: ");
        run.AssertNoSarifForAnUnknownRoot();
        Assert.False(Directory.Exists(missing));
        Assert.Empty(Directory.GetFileSystemEntries(parent.Path));
        AssertNothingInTheCurrentDirectory(output);
    }

    // A repository whose root git names but whose index cannot be listed (#834): the run names the failure of the listing,
    // the SARIF is the default one under the root git named and the run stops with exit 2. The root of the repository is
    // known, so nothing says that it is unknown.
    [Fact]
    public async Task ARepositoryWhoseIndexCannotBeListedExitsTwoWithSyGitAndWritesTheSarifUnderTheRootAsync()
    {
        using GitFixture fixture = await RepositoryAsync();

        // A raw index of four bytes: git reads no entry in it, and the listing of the index fails.
        await File.WriteAllBytesAsync(Path.Combine(fixture.Root, ".git", "index"), "DIRC"u8.ToArray(), TestContext.Current.CancellationToken);

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        // The problem names the listing that failed, not the root that is unknown.
        run.AssertFailed("sy11a-docs: SY-GIT: git ls-files -s -z: ");
        Assert.DoesNotContain("the root of the repository is unknown", run.Output, StringComparison.Ordinal);
        Assert.StartsWith(fixture.Root, run.DefaultSarifPath(), StringComparison.Ordinal);
        run.AssertErrorSarif("SY-GIT");
    }

    // A repository whose root git names but whose index cannot be listed (#834), with a committed directory link
    // between the root and the start directory: the walk of the way to the report is bounded by the root the run
    // knows, so a fully qualified output that crosses the link is refused and the link is not followed.
    [Fact]
    public async Task ARepositoryWhoseIndexCannotBeListedRefusesAFullyQualifiedOutputThroughALinkAsync()
    {
        using GitFixture fixture = await RepositoryAsync();

        // The committed directory link: the index holds it as a symlink to the directory below it, and the disk
        // holds the link itself.
        await fixture.TrackAsync("target/start/page.md", "page");
        _ = await fixture.TrackAsAsync("120000", "link", "target");
        TestLinks.Dir(Path.Combine(fixture.Root, "link"), "target");

        // A raw index of four bytes: git reads no entry in it, and the listing of the index fails.
        await File.WriteAllBytesAsync(Path.Combine(fixture.Root, ".git", "index"), "DIRC"u8.ToArray(), TestContext.Current.CancellationToken);

        string start = Path.Combine(fixture.Root, "link", "start");
        string output = Path.Combine(start, "x.sarif");

        DocsRun run = await DocsRun.RunAsync("check", "--full", "--output", output, start);

        // The link stands between the root and the start directory, and the walk of the way to the report is bounded
        // by the root: the run refuses the path, writes no SARIF and does not follow the link.
        run.AssertFailed("sy11a-docs: SY-WORKSPACE:", "is a symbolic link", Path.Combine(fixture.Root, "link"));
        Assert.StartsWith("sy11a-docs: could not check", run.Output, StringComparison.Ordinal);
        Assert.Contains("SY-WORKSPACE", run.Output, StringComparison.Ordinal);
        Assert.StartsWith("sarif: none (", run.LastLine, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(fixture.Root, "link"), run.LastLine, StringComparison.Ordinal);
        Assert.Null(run.SarifPath);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "target", "start", "x.sarif")));
    }

    // A repository whose root git names but whose index cannot be listed (#834), with a committed directory link
    // between the root and the start directory: a relative output is relative to the root the run knows, so the
    // SARIF of the failed run lands under that root and not under the start directory the run started in.
    [Fact]
    public async Task ARepositoryWhoseIndexCannotBeListedResolvesARelativeOutputUnderTheRootAsync()
    {
        using GitFixture fixture = await RepositoryAsync();

        // The committed directory link: the index holds it as a symlink to the directory below it, and the disk
        // holds the link itself.
        await fixture.TrackAsync("target/start/page.md", "page");
        _ = await fixture.TrackAsAsync("120000", "link", "target");
        TestLinks.Dir(Path.Combine(fixture.Root, "link"), "target");

        // A raw index of four bytes: git reads no entry in it, and the listing of the index fails.
        await File.WriteAllBytesAsync(Path.Combine(fixture.Root, ".git", "index"), "DIRC"u8.ToArray(), TestContext.Current.CancellationToken);

        string start = Path.Combine(fixture.Root, "link", "start");

        DocsRun run = await DocsRun.RunAsync("check", "--full", "--output", "artifacts/x.sarif", start);

        // The relative output is relative to the root git named, not to the start directory.
        run.AssertFailed("sy11a-docs: SY-GIT: git ls-files -s -z: ");
        string expected = Path.GetFullPath(Path.Combine(fixture.Root, "artifacts", "x.sarif"));
        Assert.Equal(expected, Path.GetFullPath(Assert.IsType<string>(run.SarifPath)));
        Assert.True(File.Exists(expected));
        run.AssertErrorSarif("SY-GIT");
    }

    [Theory]
    [InlineData("")]
    [InlineData("--full --affected")]
    public async Task NeitherOrBothOfFullAndAffectedExitsTwoAsync(string flags)
    {
        using GitFixture fixture = await RepositoryAsync();

        DocsRun run = await DocsRun.RunAsync(["check", .. flags.Split(' ', StringSplitOptions.RemoveEmptyEntries), fixture.Root]);

        run.AssertFailed("exactly one of --full or --affected");
        fixture.AssertNoArtifacts();
    }

    [Fact]
    public async Task AffectedIsNotImplementedYetAndExitsTwoAsync()
    {
        using GitFixture fixture = await RepositoryAsync();

        DocsRun run = await DocsRun.RunAsync("check", "--affected", fixture.Root);

        run.AssertFailed("not implemented yet");
        fixture.AssertNoArtifacts();
    }

    [Fact]
    public async Task AnUnreadableSettingsFileIsReadFromTheBlobAndTheRunIsCleanAsync()
    {
        using GitFixture fixture = await RepositoryAsync();
        await fixture.TrackAsync("sy11a-analyzers.json", BudgetFile);
        Assert.SkipUnless(TestLinks.MakeUnreadable(Path.Combine(fixture.Root, "sy11a-analyzers.json")), "a file with mode 000 is still readable here (root, Windows or no file modes)");

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        // Round 4: an unreadable working tree file falls back to the blob of the index, so the tracked settings still apply.
        run.AssertExit(0);
        Assert.Contains("session budget (claude) 32768 → 49152 bytes", run.Output, StringComparison.Ordinal);
        Assert.Empty(run.Error);
    }
}
