using System.Text.Json;
using Sy11a.Gate.FileTree;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The symbolic-link hardening of the report path (case 0009 R-002, slice 2 addendum): the checkout is untrusted, so the run never writes
/// its report through a link, and the report replaces the file at its path instead of following a link there.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class DocsReportWriterTests
{
    private static readonly string _defaultReport = Path.Combine("artifacts", "sy11a-docs", "check.sarif");

    private static async Task<GitFixture> RepositoryAsync()
    {
        GitFixture fixture = await GitFixture.CreateAsync();
        await fixture.TrackAsync("AGENTS.md", "# Agents\n");
        return fixture;
    }

    // A refused run still prints the Markdown report; its last line says that there is no SARIF and why.
    private static void AssertNoSarif(DocsRun run, string reason)
    {
        Assert.StartsWith("sy11a-docs: could not check", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("sy11a-docs: clean", run.Output, StringComparison.Ordinal);
        Assert.Contains("SY-WORKSPACE", run.Output, StringComparison.Ordinal);
        Assert.StartsWith("sarif: none (", run.LastLine, StringComparison.Ordinal);
        Assert.EndsWith(")", run.LastLine, StringComparison.Ordinal);
        Assert.Contains(reason, run.LastLine, StringComparison.Ordinal);
        Assert.Null(run.SarifPath);
    }

    // A run that refused the link: exit two, the workspace refusal on stderr with every part, and no SARIF for the stated reason.
    private static void AssertRefused(DocsRun run, string reason, params string[] errorParts)
    {
        run.AssertFailed(errorParts);
        AssertNoSarif(run, reason);
    }

    // The run exited as given and left its report, and nothing else, in the directory of the report.
    private static void AssertReportAlone(DocsRun run, int exitCode)
    {
        run.AssertExit(exitCode);
        AssertOnlyTheReport(Path.GetDirectoryName(Assert.IsType<string>(run.SarifPath))!);
    }

    // The one report file, and nothing else, sits in the directory.
    private static void AssertOnlyTheReport(string directory)
        => Assert.Equal(["check.sarif"], Directory.EnumerateFiles(directory).Select(file => Path.GetFileName(file)), StringComparer.Ordinal);

    // The rows: a scenario (see LinkLab) over the repository, the path of the report (null for the default one), the reason the run prints
    // for having no SARIF and two parts of the error beside SY-WORKSPACE. A link loop must be refused too, and without hanging.
    [Theory]
    // ALinkedDirectoryOnTheReportPathIsRefusedAndTheTargetIsUntouchedAsync
    [InlineData("dir-link {R}/artifacts -> {O}", null, TreeWriteMessages.LinkReason, "symbolic link", "artifacts")]
    // ALinkedDirectoryOnTheReportPathIsRefusedAndTheTargetIsUntouchedAsync
    [InlineData("dir-link {R}/artifacts/sy11a-docs -> {O}", null, TreeWriteMessages.LinkReason, "symbolic link", "artifacts/sy11a-docs")]
    // AnOutputThatIsASymlinkedAliasOfTheRootStillRefusesALinkInsideTheTreeAsync
    [InlineData("dir-link {H}/alias -> {R}; dir-link {R}/artifacts -> {O}", "{H}/alias/artifacts/sy11a-docs/check.sarif", TreeWriteMessages.LinkReason, "symbolic link", "")]
    // AnOutputThatIsASymlinkedAliasOfTheRootStillRefusesALinkInsideTheTreeAsync
    [InlineData("dir-link {H}/alias -> {R}; dir-link {R}/artifacts/sy11a-docs -> {O}", "{H}/alias/artifacts/sy11a-docs/check.sarif", TreeWriteMessages.LinkReason, "symbolic link", "")]
    // AnOutputThatIsASymlinkedAliasOfTheRootStillRefusesALinkInsideTheTreeAsync
    [InlineData("dir-link {H}/alias -> {R}; file-link {R}/artifacts/sy11a-docs/check.sarif -> {O}/victim", "{H}/alias/artifacts/sy11a-docs/check.sarif", TreeWriteMessages.LinkReason, "symbolic link", "")]
    // AnAliasOfASubdirectoryOfTheRootStillRefusesALinkBelowItAsync
    [InlineData("dir-link {R}/docs/artifacts -> {O}; dir-link {H}/b -> {R}/docs", "{H}/b/artifacts/sy11a-docs/check.sarif", TreeWriteMessages.LinkReason, "symbolic link", "")]
    // ALinkLoopOnTheOutputPathIsAWorkspaceRefusalWithoutHangingAsync
    [InlineData("dir-link {H}/a -> {H}/b; dir-link {H}/b -> {H}/a", "{H}/a/check.sarif", TreeWriteMessages.UnreadableReason, "", "")]
    public async Task AReportPathThroughALinkInTheTreeIsRefusedAndTheOutsideIsUntouchedAsync(string scenario, string? output, string reason, string errorPart, string otherErrorPart)
    {
        using GitFixture fixture = await RepositoryAsync();
        using LinkLab lab = LinkLab.Over(fixture.Root, scenario);

        Task<DocsRun> running = output is null ? DocsRun.RunAsync("check", "--full", fixture.Root) : DocsRun.RunAsync("check", "--full", "--output", lab.Resolve(output), fixture.Root);
        DocsRun run = await running.WaitAsync(TimeSpan.FromSeconds(60), TimeProvider.System, TestContext.Current.CancellationToken);

        AssertRefused(run, reason, "SY-WORKSPACE", errorPart, lab.Resolve(otherErrorPart));
        lab.AssertOutsideUntouched();
    }

    // The rows: a scenario over the repository, the path of the report (null for the default one), the root to check and the file the run writes.
    [Theory]
    // AWriteThroughAnOutsideDirectoryLinkSucceedsAsync
    [InlineData("dir-link {H}/out -> {O}", "{H}/out/check.sarif", "{R}", "{O}/check.sarif")]
    // AnOutputThatIsASymlinkedAliasOfTheRootWritesTheReportWhenNoLinkIsInTheTreeAsync
    [InlineData("dir-link {H}/alias -> {R}", "{H}/alias/artifacts/sy11a-docs/check.sarif", "{R}", "{R}/artifacts/sy11a-docs/check.sarif")]
    // ARootReachedThroughALinkOutsideTheTreeWithACleanPathWritesTheReportAsync
    [InlineData("dir-link {H}/repo -> {R}", null, "{H}/repo", "{R}/artifacts/sy11a-docs/check.sarif")]
    public async Task AReportPathThatNoLinkInTheTreeBlocksIsWrittenAsync(string scenario, string? output, string root, string writtenFile)
    {
        using GitFixture fixture = await RepositoryAsync();
        using LinkLab lab = LinkLab.Over(fixture.Root, scenario);

        DocsRun run = output is null ? await DocsRun.RunAsync("check", "--full", lab.Resolve(root)) : await DocsRun.RunAsync("check", "--full", "--output", lab.Resolve(output), lab.Resolve(root));

        run.AssertExit(0);
        Assert.True(File.Exists(lab.Resolve(writtenFile)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALinkedReportFileIsRefusedAndTheTargetIsUntouchedAsync(bool targetExists)
    {
        using GitFixture fixture = await RepositoryAsync();
        using TempDirectory outside = new();
        string victim = outside.Combine("authorized_keys");
        if (targetExists)
        {
            _ = outside.WriteFile("authorized_keys", "KEEP");
        }

        TestLinks.FileLink(Path.Combine(fixture.Root, _defaultReport), victim);

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        AssertRefused(run, TreeWriteMessages.LinkReason, "SY-WORKSPACE", "symbolic link");
        Assert.Equal(targetExists, File.Exists(victim));
        if (targetExists)
        {
            Assert.Equal("KEEP", await File.ReadAllTextAsync(victim, TestContext.Current.CancellationToken));
        }

        string[] expectedEntries = targetExists ? [victim] : [];
        Assert.Equal(expectedEntries, Directory.GetFileSystemEntries(outside.Path), StringComparer.Ordinal);
    }

    [Fact]
    public async Task AnUnknownRootRefusesAFullyQualifiedOutputThroughALinkInsideTheStartDirectoryAsync()
    {
        // Issue #702: the start directory holds no repository, so the start directory stands in for the tree, and a link inside it is refused.
        using LinkLab lab = LinkLab.With("make {R}/README.md; dir-link {R}/out -> {O}");

        DocsRun run = await DocsRun.RunAsync("check", "--full", "--output", lab.Resolve("{R}/out/docs.sarif"), lab.Resolve("{R}"));

        AssertRefused(run, TreeWriteMessages.LinkReason, "SY-GIT", "SY-WORKSPACE", "symbolic link");
        lab.AssertOutsideUntouched();
    }

    [Fact]
    public async Task ALinkOnTheReportPathIsRefusedBeforeAnythingIsCreatedUnderTheRootAsync()
    {
        using GitFixture fixture = await RepositoryAsync();
        using LinkLab lab = LinkLab.Over(fixture.Root, "dir-link {R}/artifacts/sy11a-docs -> {O}");

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertExit(2);
        AssertNoSarif(run, TreeWriteMessages.LinkReason);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(fixture.Root, "artifacts")));
    }

    [Fact]
    public async Task ATrackedFileNamedArtifactsIsAWorkspaceRefusalNotACrashAsync()
    {
        using GitFixture fixture = await RepositoryAsync();
        await fixture.TrackAsync("artifacts", "I am a file, not a directory");

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        AssertRefused(run, TreeWriteMessages.DirectoryReason, "sy11a-docs: SY-WORKSPACE:");
        Assert.Equal("I am a file, not a directory", await File.ReadAllTextAsync(Path.Combine(fixture.Root, "artifacts"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnOutputUnderAnOutsideLinkThatPointsIntoTheRepositoryWithoutALinkInTheTreeIsWrittenAsync()
    {
        // Round 4: the walk refuses a link whose holding directory is in the tree; an outside link into a clean subdirectory is not one.
        using GitFixture fixture = await RepositoryAsync();
        using LinkLab lab = LinkLab.Over(fixture.Root, "mkdir {R}/artifacts; dir-link {H}/lnk -> {R}/artifacts");
        string output = lab.Resolve("{H}/lnk/sy11a-docs/check.sarif");

        LinkLab.AssertClearWay(lab, output, "{R}");

        DocsRun run = await DocsRun.RunAsync("check", "--full", "--output", output, fixture.Root);

        run.AssertExit(0);
        Assert.True(File.Exists(lab.Resolve("{R}/artifacts/sy11a-docs/check.sarif")));
    }

    [Fact]
    public async Task AnOutsideLinkAtTheOutputFileIsReplacedAndItsTargetIsUntouchedAsync()
    {
        using GitFixture fixture = await RepositoryAsync();
        using TempDirectory holder = new();
        using TempDirectory real = new();
        string victim = real.WriteFile("victim.txt", "KEEP");
        string output = holder.Combine("check.sarif");
        TestLinks.FileLink(output, victim);

        DocsRun run = await DocsRun.RunAsync("check", "--full", "--output", output, fixture.Root);

        run.AssertExit(0);
        Assert.Equal("KEEP", await File.ReadAllTextAsync(victim, TestContext.Current.CancellationToken));
        Assert.Null(new FileInfo(output).LinkTarget);
        using JsonDocument sarif = run.ReadSarif(output);
        Assert.Equal("sy11a-docs", DocsRun.DriverName(sarif));
    }

    [Fact]
    public async Task AnInTreeLinkBackAtTheRootIsRefusedAsync()
    {
        using GitFixture fixture = await RepositoryAsync();
        using LinkLab lab = LinkLab.Over(fixture.Root, "dir-link {R}/self -> .");

        DocsRun run = await DocsRun.RunAsync("check", "--full", "--output", lab.Resolve("{R}/self/" + _defaultReport), fixture.Root);

        AssertRefused(run, TreeWriteMessages.LinkReason, "SY-WORKSPACE", "symbolic link");
        fixture.AssertNoArtifacts();
    }

    [Fact]
    public async Task ARunLeavesNoTempFileBesideTheReportAsync()
    {
        using GitFixture fixture = await RepositoryAsync();

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        AssertReportAlone(run, 0);
    }

    [Fact]
    public async Task AFailedRunLeavesNoTempFileBesideTheReportEitherAsync()
    {
        // A settings failure comes after the snapshot loaded, so the run knows the root and writes the default report (issue #702).
        using GitFixture fixture = await RepositoryAsync();
        await fixture.TrackAsync("sy11a-analyzers.json", """{"schemaVersion": 1,""");

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertFailed("SY-SETTINGS");
        AssertReportAlone(run, 2);
    }

    [Fact]
    public async Task AnExistingReportIsReplacedAsync()
    {
        using GitFixture fixture = await RepositoryAsync();
        string report = fixture.Write(_defaultReport, "OLD CONTENT, NOT JSON");

        DocsRun first = await DocsRun.RunAsync("check", "--full", fixture.Root);

        first.AssertExit(0);
        Assert.Equal(Path.GetFullPath(report), Path.GetFullPath(Assert.IsType<string>(first.SarifPath)));
        using (JsonDocument sarif = first.ReadSarif())
        {
            Assert.Equal("sy11a-docs", DocsRun.DriverName(sarif));
        }

        DocsRun second = await DocsRun.RunAsync("check", "--full", fixture.Root);

        second.AssertExit(0);
        using JsonDocument again = second.ReadSarif();
        Assert.Equal("clean", DocsRun.Properties(again).GetProperty("sy11a.status").GetString());
        AssertOnlyTheReport(Path.GetDirectoryName(report)!);
    }
}
