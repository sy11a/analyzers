using System.Text.Json.Nodes;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// The real <c>sy11a-lint check --changed --workspace</c> where the run stops, refuses or names a bypass: a project that does
/// not build, a workspace the gate must not write into or cannot load, an unknown base, a bypass on the change or in force.
/// Its own shared git repository (App -> Lib), reset between tests; split from <see cref="ProfileCheckEndToEndTests"/> (#864)
/// so that the two classes run in parallel.
/// </summary>
public sealed partial class ProfileCheckProblemsEndToEndTests(ProfileRepoFixture repo) : IClassFixture<ProfileRepoFixture>, IAsyncLifetime
{
    private const string Legacy = "App/Legacy.cs";

    public async ValueTask InitializeAsync() => await repo.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task UnknownBaseRef_IsExitTwoWithAnErrorReportAndNoFallbackAsync()
    {
        repo.EditLine(Legacy, "// the second legacy method", "// the second legacy method, edited");

        ProfileRun run = await repo.CheckAsync("--base", "no-such-ref");

        run.AssertExit(2);
        Assert.Equal("error", run.Status);
        Assert.Equal(2, (int)run.Report["exitCode"]!);
        Assert.Empty(run.Failing);
        Assert.Empty(run.Nearby);
        Assert.Contains(run.Problems, p => (string)p["id"]! is "SY-GIT");
        Assert.Equal(repo.ReportsDirectory, Path.GetDirectoryName(run.JsonPath));
        _ = Assert.Single(Directory.GetFiles(repo.ReportsDirectory, "*-check.json"));
    }

    [Fact]
    public async Task MissingGateJson_IsExitTwoWithAnErrorReportAsync()
    {
        File.Delete(Path.Combine(repo.Workspace, "gate.json"));

        ProfileRun run = await repo.CheckAsync();

        run.AssertErrorWithProblem("SY-WORKSPACE", "gate.json not found");
    }

    [Fact]
    public async Task EngineVersionMismatch_IsExitTwoWithAnErrorReportAsync()
    {
        repo.WriteGateJson(gate => gate["engine"]!["version"] = "0.0.0-not-this-engine");

        ProfileRun run = await repo.CheckAsync();

        run.AssertErrorWithProblem("SY-WORKSPACE", "does not match");
    }

    [Fact]
    public async Task ProjectThatNeverReachesTheCompiler_IsNotBuiltAndExitTwoAsync()
    {
        repo.Write("Lib/Directory.Build.targets", ProfileRepoFixture.NoCompileTargets);

        EditACommentInTheOldFile();
        ProfileRun run = await repo.CheckAsync();

        run.AssertErrorWithProblem("SY-NOTBUILT", "Lib");
    }

    [Fact]
    public async Task UntrackedFileWithABackslashInItsName_IsNotBuiltAndExitTwoAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a path separator on Windows");
        repo.Write("App/a\\b.cs", "namespace App;\n\ninternal sealed class Backslash\n{\n}\n");

        ProfileRun run = await repo.CheckAsync();

        AssertNotBuilt(run, "CS2001", "App");
    }

    [Fact]
    public async Task CompileErrorInAnUnchangedFileOfTheBase_IsNotBuiltAndExitTwoAsync()
    {
        repo.Write("Lib/Broken.cs", "namespace Lib;\n\ninternal sealed class Broken\n{\n    internal int Value() => ;\n}\n");
        ProfileRun run = await CheckACommentEditOnANewBaseAsync("a compile error in the base");

        AssertNotBuilt(run, "CS1525", "Lib");
    }

    [Fact]
    public async Task NoWarnInTheBaseProjectFile_IsABypassInForceAndDoesNotFailAsync()
    {
        string project = repo.Read("App/App.csproj");
        repo.Write("App/App.csproj", project.Replace("</PropertyGroup>", "  <NoWarn>$(NoWarn);CA1031</NoWarn>\n  </PropertyGroup>", StringComparison.Ordinal));
        ProfileRun run = await CheckACommentEditOnANewBaseAsync("NoWarn in the base");

        run.AssertExit(0);
        Assert.Equal("clean", run.Status);
        Assert.Empty(run.Failing);
        JsonNode bypass = Assert.Single(run.Bypasses, b => (string)b["ruleId"]! is "SY-NOWARN");
        Assert.Equal("App/App.csproj", (string)bypass["path"]!);
        Assert.Equal([Legacy], [.. bypass["coversChangedFiles"]!.AsArray().Select(n => (string)n!)]);
        Assert.Contains("## Bypasses in force", run.Run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoWarnAddedInTheWorkingTree_FailsAtItsLineAsync()
    {
        string project = repo.Read("App/App.csproj");
        repo.Write("App/App.csproj", project.Replace("</PropertyGroup>", "  <NoWarn>$(NoWarn);CA1031</NoWarn>\n  </PropertyGroup>", StringComparison.Ordinal));

        ProfileRun run = await repo.CheckAsync();

        run.AssertExit(1);
        Assert.Contains(run.Failing, f => ProfileRun.RuleOf(f) is "SY-NOWARN" && ProfileRun.PathOf(f) is "App/App.csproj");
        Assert.Empty(run.Bypasses);
    }

    // SY-TIERROLE (operator 2026-11-12): a production project that declares a tier and no role fails the profile run; the
    // finding is anchored at the added <Sy11aTestTier> line (line 5), a changed line, not at the project file's 1:1.
    [Fact]
    public async Task ProductionProjectDeclaringATier_FailsWithTierRoleAsync()
    {
        InsertBefore("App/App.csproj", "</PropertyGroup>", "  <Sy11aTestTier>small</Sy11aTestTier>\n  ");

        ProfileRun run = await repo.CheckAsync();

        AssertFailsWithTierRoleAt(run, "App/App.csproj", 5);
    }

    // Puts `insert` before each `marker` in the repository file `path`.
    private void InsertBefore(string path, string marker, string insert)
    {
        string text = repo.Read(path);
        repo.Write(path, text.Replace(marker, insert + marker, StringComparison.Ordinal));
    }

    private static void AssertFailsWithTierRoleAt(ProfileRun run, string path, int line) => AssertFailsAt(run, "SY-TIERROLE", path, line);

    // The run fails (exit 1) with a `ruleId` finding at `path`:`line` in the failing list.
    private static void AssertFailsAt(ProfileRun run, string ruleId, string path, int line)
    {
        run.AssertExit(1);
        Assert.Contains(run.Failing, f => string.Equals(ProfileRun.RuleOf(f), ruleId, StringComparison.Ordinal) && string.Equals(ProfileRun.PathOf(f), path, StringComparison.Ordinal) && ProfileRun.LineOf(f) == line);
    }

    // E1 (#1246 ruling 1): a tier declared in eng/tier.props, imported from Directory.Build.props, is outside every project's
    // directory chain; the build records the import, so SY-TIERROLE is anchored at the element there (line 3), a changed
    // line, instead of the project file's 1:1 a profile run never fails.
    [Fact]
    public async Task ProductionProjectsImportingATierFromOutsideTheirChain_FailWithTierRoleAtTheImportedFileAsync()
    {
        repo.Write("eng/tier.props", "<Project>\n  <PropertyGroup>\n    <Sy11aTestTier>small</Sy11aTestTier>\n  </PropertyGroup>\n</Project>\n");

        InsertBefore("Directory.Build.props", "</Project>", "  <Import Project=\"eng/tier.props\" />\n");

        ProfileRun run = await repo.CheckAsync();

        AssertFailsWithTierRoleAt(run, "eng/tier.props", 3);
        Assert.DoesNotContain(run.Failing, f => ProfileRun.RuleOf(f) is "SY-TIERROLE" && ProfileRun.LineOf(f) is 1);
    }

    // Opus review M2 of 92985711 (#1246 residual): a gated NoWarn set in a file outside the repository, imported on an added
    // line of Directory.Build.props. The record does not name the import that pulled the file in, so the finding anchors at
    // every candidate <Import>, the SDK's implicit one at the project file's Project line and the added one; the added line
    // is changed, so the bypass is new and fails the run. 92985711 anchored at the first candidate in event order (the SDK
    // import, an unchanged project-file line), listed the bypass as in force and exited 0.
    // The shared file lies outside the repository in a home folder every sandbox shows read-only: beside the repository
    // (under ~/.cache/sy11a-lint-e2e) the home tmpfs (#1473) hides it, as /tmp's tmpfs does.
    [Fact]
    public async Task AGatedNoWarnFromAnOutOfRepositoryImportAddedInDirectoryBuildProps_FailsAtTheImportLineAsync()
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "sy11a-lint-e2e", Guid.NewGuid().ToString("N"));
        string shared = Path.Combine(folder, "shared.props");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(shared, "<Project>\n  <PropertyGroup>\n    <NoWarn>$(NoWarn);CA1031</NoWarn>\n  </PropertyGroup>\n</Project>\n", TestContext.Current.CancellationToken);
        try
        {
            InsertBefore("Directory.Build.props", "</Project>", $"  <Import Project=\"{shared}\" />\n");
            AssertFailsAt(await repo.CheckAsync(), "SY-NOWARN", "Directory.Build.props", LineOf("Directory.Build.props", shared));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // The 1-based line of the repository file `path` that holds `text`.
    private int LineOf(string path, string text) =>
        Array.FindIndex(repo.Read(path).Split('\n'), l => l.Contains(text, StringComparison.Ordinal)) + 1;

    // SY-LAYOUT does not run in profile mode (decision 0008: the gate does not impose its layout on a repository it does
    // not own): App turned into a test project in place, outside tests/, still gets no SY-LAYOUT in any list of the report.
    [Fact]
    public async Task TestProjectOutsideTests_IsNoLayoutFindingInProfileModeAsync()
    {
        string project = repo.Read("App/App.csproj");
        repo.Write("App/App.csproj", project.Replace("</PropertyGroup>", "  <Sy11aTestTier>small</Sy11aTestTier>\n  <Sy11aTestSupport>true</Sy11aTestSupport>\n  </PropertyGroup>", StringComparison.Ordinal));

        ProfileRun run = await repo.CheckAsync();

        Assert.DoesNotContain(run.Problems, p => (string)p["id"]! is "SY-NOTBUILT" or "SY-BUILD");
        Assert.DoesNotContain(run.Failing.Concat(run.Warnings).Concat(run.Nearby).Concat(run.Bypasses), f => ProfileRun.RuleOf(f) is "SY-LAYOUT");
        Assert.DoesNotContain("SY-LAYOUT", run.Run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UntrackedEditorconfigLoweringASeverity_FailsAsANewBypassAsync()
    {
        repo.Write("App/.editorconfig", "[*.cs]\ndotnet_diagnostic.CA1861.severity = none\n");

        ProfileRun run = await repo.CheckAsync();

        AssertFailsAt(run, "SY-SEVERITY", "App/.editorconfig", 2);
        Assert.Empty(run.Bypasses);
    }

    [Fact]
    public async Task WorkspaceInsideTheRepository_IsExitTwoAsync()
    {
        string workspace = NewDirectoryInTheRepository("inside-workspace");
        await File.WriteAllTextAsync(Path.Combine(workspace, "gate.json"), ProfileRepoFixture.ValidGateJson(repo.Root).ToJsonString(), TestContext.Current.CancellationToken);

        (ToolRun run, string statusBefore) = await CheckRawWithStatusAsync(workspace);

        await AssertNothingWrittenAsync(run, workspace, statusBefore);
    }

    [Fact]
    public async Task WorkspaceThatIsASymlinkIntoTheRepository_IsExitTwoAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a symlink needs a privilege on Windows");
        string target = NewDirectoryInTheRepository("symlinked-workspace");
        await File.WriteAllTextAsync(Path.Combine(target, "gate.json"), ProfileRepoFixture.ValidGateJson(repo.Root).ToJsonString(), TestContext.Current.CancellationToken);
        string link = Path.Combine(E2eRoot.Path, "sy11a-lint-prof-link-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateSymbolicLink(link, target);
        try
        {
            Assert.False(Path.GetFullPath(link).StartsWith(repo.Root, StringComparison.Ordinal), "the link itself lies outside the repository.");

            (ToolRun run, string statusBefore) = await CheckRawWithStatusAsync(link);

            await AssertNothingWrittenAsync(run, target, statusBefore);
            Assert.False(Directory.Exists(Path.Combine(link, "reports")), "the symlinked workspace got a reports directory.");
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public async Task WorkspaceInsideTheRepositoryWithoutGateJson_WritesNothingAsync()
    {
        string workspace = NewDirectoryInTheRepository("inside-no-gate");
        (ToolRun run, string statusBefore) = await CheckRawWithStatusAsync(workspace);

        await AssertNothingWrittenBeforeLoadAsync(run, workspace, statusBefore);
    }

    [Fact]
    public async Task WorkspaceInsideTheRepositoryWithAWrongEngineVersion_WritesNothingAsync()
    {
        string workspace = NewDirectoryInTheRepository("inside-wrong-engine");
        JsonObject gate = ProfileRepoFixture.ValidGateJson(repo.Root);
        gate["engine"] = new JsonObject { ["version"] = "0.0.0-not-this-engine" };
        await File.WriteAllTextAsync(Path.Combine(workspace, "gate.json"), gate.ToJsonString(), TestContext.Current.CancellationToken);
        (ToolRun run, string statusBefore) = await CheckRawWithStatusAsync(workspace);

        await AssertNothingWrittenBeforeLoadAsync(run, workspace, statusBefore);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkspaceOutsideEveryRepositoryWithABadGateJson_WritesTheErrorReportAsync(bool invalidJson)
    {
        string workspace = Path.Combine(E2eRoot.Path, "sy11a-lint-prof-bad-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(workspace);
        try
        {
            // The same rule as the production probe: a `.git` directory or file on the way up, or a `.git` path segment.
            for (DirectoryInfo? dir = new(workspace); dir is not null; dir = dir.Parent)
            {
                Assert.SkipWhen(Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")), "the temporary directory lies inside a git work tree.");
                Assert.SkipWhen(dir.Name is ".git", "the temporary directory has a .git path segment.");
            }

            if (invalidJson)
            {
                await File.WriteAllTextAsync(Path.Combine(workspace, "gate.json"), "{ not json", TestContext.Current.CancellationToken);
            }

            ToolRun run = await ToolHarness.RunAsync(["check", "--changed", "--workspace", workspace], repo.ToolEnvironment());

            run.AssertExit(2);
            string reports = Path.Combine(workspace, "reports");
            Assert.True(Directory.Exists(reports), "no reports directory in a workspace outside every repository." + Environment.NewLine + run.Describe());
            Assert.NotEmpty(Directory.GetFiles(reports));
            Assert.Contains("report: ", run.Stdout, StringComparison.Ordinal);
            Assert.Contains(Directory.GetFiles(reports, "*.json"), f => File.ReadAllText(f).Contains("SY-WORKSPACE", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    // An ancestor with only a `.git` FILE (a worktree or submodule marker) makes the workspace "inside a repository" for the
    // probe, even though it is outside the target repository: nothing is written. The result must not depend on the locale.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkspaceBelowAnAncestorWithOnlyAGitFileAndABadGateJson_WritesNothingAsync(bool germanLocale)
    {
        string outer = Path.Combine(E2eRoot.Path, "sy11a-lint-prof-gitfile-" + Guid.NewGuid().ToString("N"));
        string workspace = Path.Combine(outer, "ws");
        _ = Directory.CreateDirectory(workspace);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(outer, ".git"), "gitdir: /nowhere", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(workspace, "gate.json"), "{ not json", TestContext.Current.CancellationToken);
            Dictionary<string, string>? environment = germanLocale
                ? new(StringComparer.Ordinal) { ["LC_ALL"] = "de_DE.UTF-8", ["LANGUAGE"] = "de" }
                : null;

            ToolRun run = await ToolHarness.RunAsync(["check", "--changed", "--workspace", workspace], repo.ToolEnvironment(environment));

            run.AssertExit(2);
            Assert.False(Directory.Exists(Path.Combine(workspace, "reports")), "a reports directory was created below a .git file." + Environment.NewLine + run.Describe());
            Assert.Contains("SY-WORKSPACE", run.Stderr, StringComparison.Ordinal);
            Assert.Contains("gate.json", run.Stderr, StringComparison.Ordinal);
            Assert.DoesNotContain("report: ", run.Stdout, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(outer, recursive: true);
        }
    }

    [Fact]
    public async Task WorkspaceInAnotherRepositoryWithABadGateJson_WritesNothingAsync()
    {
        string other = Path.Combine(E2eRoot.Path, "sy11a-lint-prof-other-" + Guid.NewGuid().ToString("N"));
        try
        {
            await Git.InitAsync(other);
            await File.WriteAllTextAsync(Path.Combine(other, "gate.json"), "{ not json", TestContext.Current.CancellationToken);
            string statusBefore = await Git.RunAsync(other, "status", "--porcelain", "--ignored");

            ToolRun run = await ToolHarness.RunAsync(["check", "--changed", "--workspace", other], repo.ToolEnvironment());

            run.AssertExit(2);
            Assert.False(Directory.Exists(Path.Combine(other, "reports")), "a reports directory was created in the other repository.");
            Assert.Equal(statusBefore, await Git.RunAsync(other, "status", "--porcelain", "--ignored"));
            Assert.Contains("SY-WORKSPACE", run.Stderr, StringComparison.Ordinal);
            Assert.DoesNotContain("report: ", run.Stdout, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(other, recursive: true);
        }
    }

    // The workspace is inside the repository and gate.json could not be loaded: nothing is known to be safe, so no file is
    // written; the problem is on stderr and the Markdown on stdout.
    private async Task AssertNothingWrittenBeforeLoadAsync(ToolRun run, string workspace, string statusBefore)
    {
        await AssertExitTwoAndNoReportsAsync(run, workspace, statusBefore);
        Assert.Contains("SY-WORKSPACE", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("gate.json", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("report: ", run.Stdout, StringComparison.Ordinal);
    }

    // R-001 / R-004: a workspace inside the repository gets no file. The Markdown error report is on stdout, the problem on
    // stderr, the exit code 2, and the repository's status is what it was before the run.
    private async Task AssertNothingWrittenAsync(ToolRun run, string workspace, string statusBefore)
    {
        await AssertExitTwoAndNoReportsAsync(run, workspace, statusBefore);
        foreach (string output in new[] { run.Stderr, run.Stdout })
        {
            Assert.Contains("SY-WORKSPACE", output, StringComparison.Ordinal);
            Assert.Contains("must not be inside the repository", output, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("report: ", run.Stdout, StringComparison.Ordinal);
    }

    private string NewDirectoryInTheRepository(string name) => Directory.CreateDirectory(repo.FullPath(name)).FullName;

    // The repository's status right before the run (with ignored files), and the raw run against the workspace.
    private async Task<(ToolRun Run, string StatusBefore)> CheckRawWithStatusAsync(string workspace)
    {
        string statusBefore = await Git.RunAsync(repo.Root, "status", "--porcelain", "--ignored");
        return (await ToolHarness.RunAsync(["check", "--changed", "--workspace", workspace], repo.ToolEnvironment()), statusBefore);
    }

    // Exit 2, no reports directory in the workspace, and the repository's status what it was before the run.
    private async Task AssertExitTwoAndNoReportsAsync(ToolRun run, string workspace, string statusBefore)
    {
        run.AssertExit(2);
        Assert.False(Directory.Exists(Path.Combine(workspace, "reports")), "a reports directory was created in the workspace.");
        Assert.Equal(statusBefore, await Git.RunAsync(repo.Root, "status", "--porcelain", "--ignored"));
    }

    // Exit 2 with an error report whose SY-NOTBUILT problem names the compiler error code and the project.
    private static void AssertNotBuilt(ProfileRun run, string code, string project)
    {
        run.AssertExit(2);
        Assert.Equal("error", run.Status);
        Assert.Contains(run.Problems, p => (string)p["id"]! is "SY-NOTBUILT" && ((string)p["message"]!).Contains(code, StringComparison.Ordinal) && ((string)p["message"]!).Contains(project, StringComparison.Ordinal));
    }

    // Commits what the test wrote as the new base, then checks a comment edit of the old file on top of it.
    private async Task<ProfileRun> CheckACommentEditOnANewBaseAsync(string baseMessage)
    {
        await repo.CommitOnBaseAsync(baseMessage);
        EditACommentInTheOldFile();
        return await repo.CheckAsync();
    }

    // A comment edit in the old file, so the run has a change but no new finding.
    private void EditACommentInTheOldFile()
        => repo.EditLine(Legacy, "// the second legacy method", "// the second legacy method, edited");
}
