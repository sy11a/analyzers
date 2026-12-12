namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>init</c> against real MSBuild: the tool runs as a child process on small solutions in temp directories — the
/// refuse-to-clobber contract of the manifest, from the top-of-run pre-check to the last look before the shared write.
/// </summary>
public sealed class InitCliTests
{
    // init on `target` from the directory, asserted to exit with `exitCode`.
    private static async Task<CommandRun> InitAsync(TempDirectory directory, string target, int exitCode)
    {
        CommandRun run = await ArchTool.RunAsync(directory.Path, TestContext.Current.CancellationToken, "init", target);
        Assert.True(run.ExitCode == exitCode, run.Describe());
        return run;
    }

    [Fact]
    public async Task Init_WritesTheDraftAndASecondRunRefusesWithoutTouchingTheFileAsync()
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.Layered(directory);
        string manifest = directory.Combine("architecture.yaml");

        CommandRun first = await InitAsync(directory, solution, exitCode: 0);

        Assert.Equal(FixtureSolutions.LayeredDraftYaml, await File.ReadAllTextAsync(manifest, TestContext.Current.CancellationToken));
        Assert.Contains($"drafted {manifest}", first.Output, StringComparison.Ordinal);
        Assert.Contains("layers: 2", first.Output, StringComparison.Ordinal);
        Assert.Contains("rules: 2", first.Output, StringComparison.Ordinal);
        Assert.Contains("metric_debt: 2 entries", first.Output, StringComparison.Ordinal);

        byte[] before = await File.ReadAllBytesAsync(manifest, TestContext.Current.CancellationToken);
        CommandRun second = await InitAsync(directory, solution, exitCode: 2);

        Assert.Contains("already exists", second.Error, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllBytesAsync(manifest, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Init_AnEdgeThatOnlyACrefHasIsAllowedInTheDraftAsync()
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.CrefOnly(directory);

        _ = await InitAsync(directory, solution, exitCode: 0);

        string manifest = await File.ReadAllTextAsync(directory.Combine("architecture.yaml"), TestContext.Current.CancellationToken);
        Assert.Contains("  - from: \"App-Docs\"\n    to: [\"App-Other\"]\n", manifest, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_ANamespaceCycleEndsWithExitCodeTwoAndWritesNothingAsync()
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.Cyclic(directory);

        CommandRun run = await InitAsync(directory, solution, exitCode: 2);

        Assert.Contains("namespace cycle: A → B → A", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(directory.Combine("architecture.yaml")), run.Describe());
    }

    // #1320: a Visual Basic, an F# or an unknown project type next to the C# project fails closed in the load, not in the restore.
    [Theory]
    [MemberData(nameof(FixtureSolutions.UnloadableProjectKinds), MemberType = typeof(FixtureSolutions))]
    public async Task Init_AWorkspaceFailureEndsWithExitCodeTwoAndTheDiagnosticAsync(string kind)
    {
        using TempDirectory directory = new();

        CommandRun run = await ArchTool.AssertLoadFailsAsync(directory, kind, "load failed:", static r => r.Error, "init");

        Assert.False(File.Exists(directory.Combine("architecture.yaml")), run.Describe());
    }

    // A link standing where the manifest belongs never reaches the shared
    // write: `File.Exists` counts the link entry itself on this runtime (a
    // dangling link "exists"), so the top-of-run pre-check refuses it with
    // the refuse-to-clobber words and the link is left as it stood. A
    // manifest the restore plants after that pre-check is the pin's refusal
    // (#1419, the row below).
    [Fact]
    public async Task Init_AManifestPathThatIsASymlink_IsRefusedBeforeTheWriteAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Creating symbolic links needs Linux (Windows needs a privilege).");
        using TempDirectory directory = new("bin");
        string solution = FixtureSolutions.Layered(directory);
        string manifest = directory.Combine("architecture.yaml");
        _ = File.CreateSymbolicLink(manifest, Path.Combine(Path.GetDirectoryName(directory.Path)!, "outside.yaml"));

        CommandRun run = await InitAsync(directory, solution, exitCode: 2);

        Assert.Contains($"sy11a-arch: {manifest} already exists; remove it before running init", run.Error, StringComparison.Ordinal);
        Assert.NotNull(File.ResolveLinkTarget(manifest, returnFinalTarget: false));
    }

    // #880's review planted the manifest from the project's own restore, after
    // the top-of-run pre-check, to reach the no-replace write. Since #1419
    // the restore runs under the repository pin: architecture.yaml at the
    // root (the project's directory here, the manifest's home) is pinned
    // whatever its state, so a manifest the restore plants is the pin's
    // SY-SANDBOX refusal after the load, exit 2, before any draft or write -
    // never the refuse-to-clobber words of the write. The planted bytes
    // survive it. The no-replace refusal itself stays covered by
    // TreeReportFileTests (a no-replace write onto a target that exists).
    // init runs on the project because restoring a project is what
    // certainly runs the planting target (a solution's restore traversal is
    // not).
    [Fact]
    public async Task Init_AManifestThatTheRestorePlants_IsRefusedByThePinAndLeftAloneAsync()
    {
        using TempDirectory directory = new();
        _ = FixtureSolutions.LayeredWhoseRestorePlantsTheManifest(directory);
        string project = directory.Combine("App", "App.csproj");
        string manifest = directory.Combine("App", "architecture.yaml");

        CommandRun run = await InitAsync(directory, project, exitCode: 2);

        Assert.Contains("sy11a-arch: load failed: SY-SANDBOX: the sandboxed restore or workspace load changed architecture.yaml in the repository", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("already exists", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("sy11a-arch: drafted", run.Output, StringComparison.Ordinal);
        Assert.Equal("planted mid-run", (await File.ReadAllTextAsync(manifest, TestContext.Current.CancellationToken)).Trim());
    }

    // #880's review: a link standing where the manifest belongs does not
    // always stop at the top-of-run pre-check. `File.Exists` counts the
    // link entry itself on this runtime, so a dangling link is refused
    // there — but a link to a directory is not a file, and the pre-check
    // lets it through. The shared write refuses it then, with the one
    // wording of every gate, and the link is left as it stood.
    [Fact]
    public async Task Init_AManifestPathThatIsALinkToADirectory_IsRefusedByTheSharedWriteAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Creating symbolic links needs Linux (Windows needs a privilege).");
        using TempDirectory directory = new("bin");
        string solution = FixtureSolutions.Layered(directory);
        string manifest = directory.Combine("architecture.yaml");
        string outside = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(directory.Path)!, "outside")).FullName;
        _ = File.CreateSymbolicLink(manifest, outside);

        CommandRun run = await InitAsync(directory, solution, exitCode: 2);

        Assert.Contains($"could not write {manifest}", run.Error, StringComparison.Ordinal);
        Assert.Contains($"{manifest} is a symbolic link; the report would leave the repository through it", run.Error, StringComparison.Ordinal);
        Assert.NotNull(File.ResolveLinkTarget(manifest, returnFinalTarget: false));
    }
}
