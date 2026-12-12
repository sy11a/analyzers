using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using static Sy11a.Arch.Tests.OfflineConsumer;
using static Sy11a.Arch.Tests.ReportJson;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The repository pin across the sandboxed load (#1419): repository code that runs during the restore or the design-time build
/// is bound to a writable repository, and the gate reads architecture.yaml, the hand-written sources and the working tree only
/// after it. A restore target that weakens the manifest, makes one, or retargets a tracked link, and a design-time target that
/// rewrites a tracked or an untracked source, are each SY-SANDBOX (exit 2) naming the changed path - under <c>check --full</c>,
/// <c>check --affected</c>, profile mode (<c>check --changed --workspace</c>) and a root outside git - never the verdict over the
/// weakened tree. In profile mode the workspace's architecture.yaml, gate.json and verdicts.yaml are held too (SY-SANDBOX naming
/// the file in the workspace), and a root architecture.yaml that is a link or a second hard name is SY-MANIFEST, never followed.
/// A target that writes only build output, ignored paths or a new marker leaves the load its normal verdict.
/// Each row runs <c>sy11a-arch</c> as a child process on a consumer under a test-owned <c>HOME</c> (warm), <c>XDG_CACHE_HOME</c>
/// and <c>TMPDIR</c>, as LoadSandboxTests does; a host without a usable bwrap skips them. On the base commit (8b5ca0ce3) every
/// refusal row got the verdict of the weakened tree instead (exit 0 or 1, no SY-SANDBOX).
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class RepositoryPinLoadTests : IDisposable
{
    private const string ChangedWords = "the sandboxed restore or workspace load changed ";

    private const string UsingThing = "namespace App\n{\n    public class Thing\n    {\n        public Core.Engine Part = new Core.Engine();\n    }\n}\n";

    private readonly SandboxConsumer _consumer = new();

    public void Dispose() => _consumer.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Write(string relativePath, string content) => _consumer.Temp.WriteFile(Path.Combine("repo", relativePath), content);

    // The tool on `arguments` from `directory`; a crash of the tool itself is not a verdict.
    private async Task<CommandRun> ArchAsync(string directory, params string[] arguments)
    {
        CommandRun run = await CommandRunner.RunAsync("dotnet", [ArchTool.ToolPath, .. arguments], directory, _consumer.Environment(), Token);
        Assert.False(run.Error.Contains("Unhandled exception.", StringComparison.Ordinal), "sy11a-arch crashed: " + run.Describe());
        return run;
    }

    private static async Task GitAsync(string directory, params string[] arguments)
    {
        CommandRun run = await CommandRunner.RunAsync("git", arguments, directory, CommandRunner.NoEnvironment, Token);
        Assert.True(run.ExitCode is 0, "git " + string.Join(' ', arguments) + System.Environment.NewLine + run.Describe());
    }

    // git init in the repository and everything written so far committed (bin/, obj/ and artifacts/ ignored).
    private async Task CommitAsync()
    {
        await GitAsync(_consumer.Repository, "init", "-q");
        await GitAsync(_consumer.Repository, "add", "-A");
        await GitAsync(_consumer.Repository, "-c", "user.name=fixture", "-c", "user.email=fixture@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "fixture");
    }

    // MSBuild `tasks` that run in Core's restore only: InitialTargets and the restore graph entry, gated on the restore's own
    // properties, so the design-time build of the load does not run them.
    private static string RestorePlanting(string tasks)
    {
        string target = "  <Target Name=\"PlantOnRestore\" BeforeTargets=\"Restore;_GenerateRestoreGraphProjectEntry\" Condition=\"'$(MSBuildIsRestoring)' == 'true' or '$(ExcludeRestorePackageImports)' == 'true'\">\n"
            + tasks
            + "  </Target>\n";
        return Project(target).Replace("<Project Sdk=\"Microsoft.NET.Sdk\">", "<Project Sdk=\"Microsoft.NET.Sdk\" InitialTargets=\"PlantOnRestore\">", StringComparison.Ordinal);
    }

    // A Copy of the repository file `source` over the repository file `destination`, from a project one folder down.
    private static string CopyTask(string source, string destination)
        => "    <Copy SourceFiles=\"$(MSBuildThisFileDirectory)../" + source + "\" DestinationFiles=\"$(MSBuildThisFileDirectory)../" + destination + "\" />\n";

    // A design-time target (BeforeTargets CoreCompile, DesignTimeBuild only, so the restore does not run it) that copies the
    // repository's clean.txt over `destination`.
    private static string DesignTimeRewrite(string destination)
    {
        return "  <Target Name=\"RewriteAtDesignTime\" BeforeTargets=\"CoreCompile\" Condition=\"'$(DesignTimeBuild)' == 'true'\">\n"
            + CopyTask("clean.txt", destination)
            + "  </Target>\n";
    }

    // The profile `run`, asserted to have exited with `exitCode`; the one arch report it wrote.
    private static async Task<JsonNode> ProfileReportAsync(ProfileWorkspaceFixture fixture, CommandRun run, int exitCode)
    {
        Assert.True(run.ExitCode == exitCode, run.Describe());
        string path = Assert.Single(Directory.GetFiles(Path.Combine(fixture.Workspace, "reports"), "*-arch.json"));
        return JsonNode.Parse(await File.ReadAllTextAsync(path, Token))!;
    }

    // The profile report's one problem: SY-SANDBOX naming `path` as changed in `where` ("the repository", "the workspace").
    private static void AssertProfilePinRefusal(JsonNode report, string path, string where)
        => Assert.Contains(ChangedWords + path + " in " + where, Text(OnlyProblem(report, "SY-SANDBOX"), "message"), StringComparison.Ordinal);

    // App (namespace App) references Core and uses Core.Engine in App/Thing.cs; the manifest (when written) allows App nothing
    // but the BCL, so the honest verdict is SYA1002, exit 1. weak.txt holds a manifest that allows the edge. Core's restore runs
    // `restoreTasks`; App's project file carries `appItems`.
    private string EdgeFixture(string restoreTasks = "", string appItems = "", bool withManifest = true)
    {
        _ = Write(".gitignore", "bin/\nobj/\nartifacts/\n");
        if (withManifest)
        {
            _ = Write("architecture.yaml", CheckFixtures.AppDoesNotUseCore);
        }

        _ = Write("weak.txt", CheckFixtures.AppUsesCore);
        _ = Write("Core/Core.csproj", restoreTasks.Length is 0 ? Project(string.Empty) : RestorePlanting(restoreTasks));
        _ = Write("Core/Engine.cs", "namespace Core\n{\n    public class Engine\n    {\n    }\n}\n");
        _ = Write("App/App.csproj", Project(CheckFixtures.ProjectReferences("../Core/Core.csproj") + appItems));
        _ = Write("App/Thing.cs", UsingThing);
        return Write("Fixture.slnx", "<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"Core/Core.csproj\" />\n</Solution>\n");
    }

    // Exit 2, `id` the one problem and no finding at all (no SYA1002, no verdict); the problem's message.
    private async Task<string> OnlyProblemMessageAsync(CommandRun run, string id)
    {
        Assert.True(run.ExitCode is 2, run.Describe());
        SarifReport report = await SarifReport.ReadAsync(_consumer.SarifPath, Token);
        Assert.Equal([id], report.ProblemIds);
        Assert.Empty(report.Results);
        return await _consumer.ProblemMessageAsync(id, Token);
    }

    // Exit 2, the one problem SY-SANDBOX naming `path` as the changed one, and no finding at all.
    private async Task AssertPinRefusalAsync(CommandRun run, string path)
    {
        string message = await OnlyProblemMessageAsync(run, "SY-SANDBOX");
        Assert.True(message.Contains(ChangedWords + path + " in the repository", StringComparison.Ordinal), message + System.Environment.NewLine + run.Describe());
    }

    // Row 1: Core's restore copies weak.txt over the committed architecture.yaml, which would allow the forbidden App -> Core
    // edge. On the base commit the gate read the weakened manifest after the load: exit 0, no SYA1002.
    [Fact]
    public async Task ARestoreThatWeakensTheCommittedManifest_IsSySandboxWithNoVerdictAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        string solution = EdgeFixture(CopyTask("weak.txt", "architecture.yaml"));
        await CommitAsync();

        CommandRun run = await ArchAsync(_consumer.Repository, "check", "--full", solution);

        await AssertPinRefusalAsync(run, "architecture.yaml");
        Assert.Equal(CheckFixtures.AppUsesCore, await File.ReadAllTextAsync(Path.Combine(_consumer.Repository, "architecture.yaml"), Token));
    }

    // Row 3: a root with no architecture.yaml; Core's restore makes one that allows the edge. The manifest path is pinned
    // whatever its state, so its appearance is the change. On the base commit: exit 0 under the planted manifest.
    [Fact]
    public async Task ARestoreThatMakesTheManifest_IsSySandboxAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        string solution = EdgeFixture(CopyTask("weak.txt", "architecture.yaml"), withManifest: false);
        await CommitAsync();

        CommandRun run = await ArchAsync(_consumer.Repository, "check", "--full", solution);

        await AssertPinRefusalAsync(run, "architecture.yaml");
    }

    // Rows 2, 4 and 5 (--affected): a design-time target rewrites a source that uses Core into one that does not. App/Thing.cs
    // is tracked (and edited after the commit, so --affected selects App); App/Extra.cs is untracked and not ignored. On the
    // base commit the rebuild read the rewritten source: the forbidden use was gone from the verdict.
    [Theory]
    [InlineData("App/Thing.cs", "--full")]
    [InlineData("App/Extra.cs", "--full")]
    [InlineData("App/Thing.cs", "--affected")]
    public async Task ADesignTimeTargetThatRewritesASource_IsSySandboxNamingItAsync(string rewritten, string mode)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        string solution = EdgeFixture(appItems: DesignTimeRewrite(rewritten));
        await CommitAsync();
        _ = Write("App/Thing.cs", UsingThing + "// edited after the commit\n");
        string className = Path.GetFileNameWithoutExtension(rewritten);
        if (rewritten is "App/Extra.cs")
        {
            _ = Write(rewritten, "namespace App\n{\n    public class Extra\n    {\n        public Core.Engine Other = new Core.Engine();\n    }\n}\n");
        }

        _ = Write("clean.txt", "namespace App\n{\n    public class " + className + "\n    {\n    }\n}\n");
        string[] arguments = mode is "--affected" ? ["check", "--affected", "--base", "HEAD", solution] : ["check", "--full", solution];

        CommandRun run = await ArchAsync(_consumer.Repository, arguments);

        Assert.DoesNotContain("Core.Engine", await File.ReadAllTextAsync(Path.Combine(_consumer.Repository, rewritten), Token), StringComparison.Ordinal);
        await AssertPinRefusalAsync(run, rewritten);
    }

    // Row 5, profile mode: check --changed --workspace on a committed base with the design-time target rewriting the changed
    // App/Code.cs. The workspace manifest is outside the repository; the repository's own tree is pinned. On the base commit
    // the run judged the rewritten file. The workspace lies under the run's HOME: outside it, a workspace whose parents the
    // account can write is refused before the load (#1447), and no report reaches it.
    [Fact]
    public async Task ProfileMode_ADesignTimeRewriteOfASource_IsASySandboxProblemAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(
            Project(DesignTimeRewrite("App/Code.cs")),
            "namespace Shop.Web\n{\n    public class Page\n    {\n    }\n}\n",
            Token);
        fixture.MoveWorkspaceUnder(_consumer.Home);
        fixture.WriteManifest("version: 1\nrules: []\n");
        fixture.WriteRepositoryFile("clean.txt", "namespace Shop.Web\n{\n    public class Page\n    {\n        public int Rewritten;\n    }\n}\n");
        await fixture.CommitBaseAsync(Token);
        fixture.WriteRepositoryFile("App/Code.cs", "namespace Shop.Web\n{\n    public class Page\n    {\n        public int Changed;\n    }\n}\n");

        JsonNode report = await ProfileReportAsync(fixture, await ArchAsync(fixture.Repository, "check", "--changed", "--workspace", fixture.Workspace), exitCode: 2);

        AssertProfilePinRefusal(report, "App/Code.cs", "the repository");
        Assert.Contains("Rewritten", await File.ReadAllTextAsync(Path.Combine(fixture.Repository, "App", "Code.cs"), Token), StringComparison.Ordinal);
    }

    // Row 6: no git repository (the lexical fallback root, pinned by the walk); Core's restore rewrites App/Thing.cs. On the
    // base commit: exit 0, the use was gone.
    [Fact]
    public async Task OutsideGit_ARestoreThatRewritesASource_IsSySandboxAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        string solution = EdgeFixture(CopyTask("clean.txt", "App/Thing.cs"));
        _ = Write("clean.txt", "namespace App\n{\n    public class Thing\n    {\n    }\n}\n");
        Assert.False(Directory.Exists(Path.Combine(_consumer.Repository, ".git")));

        CommandRun run = await ArchAsync(_consumer.Repository, "check", "--full", solution);

        await AssertPinRefusalAsync(run, "App/Thing.cs");
    }

    // Row 8: a tracked link retargeted by Core's restore to a file with the same bytes. The bytes the gate reads through it
    // are equal; the link is not. On the base commit: exit 1 with the SYA1002, the retarget went unseen.
    [Fact]
    public async Task ARestoreThatRetargetsATrackedLinkToIdenticalBytes_IsSySandboxAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        string solution = EdgeFixture("    <Exec Command=\"ln -sfn b.md &quot;$(MSBuildThisFileDirectory)../docs/note.md&quot;\" />\n");
        _ = Write("docs/a.md", "same bytes\n");
        _ = Write("docs/b.md", "same bytes\n");
        _ = File.CreateSymbolicLink(Path.Combine(_consumer.Repository, "docs", "note.md"), "a.md");
        await CommitAsync();

        CommandRun run = await ArchAsync(_consumer.Repository, "check", "--full", solution);

        Assert.Equal("b.md", new FileInfo(Path.Combine(_consumer.Repository, "docs", "note.md")).LinkTarget);
        await AssertPinRefusalAsync(run, "docs/note.md");
    }

    // Row 7 (control, not a vacuity row): Core's restore writes into its obj/ and bin/ (ignored) and makes a new untracked
    // marker. None is a pinned path: the load proceeds to its honest verdict, the SYA1002, exit 1.
    [Fact]
    public async Task ARestoreThatWritesOnlyBuildOutputIgnoredPathsOrANewMarker_KeepsTheVerdictAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        string solution = EdgeFixture(
            "    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/obj/planted.txt\" Lines=\"planted\" Overwrite=\"true\" />\n"
            + "    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/bin/planted.txt\" Lines=\"planted\" Overwrite=\"true\" />\n"
            + "    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/restore.ran\" Lines=\"ran\" Overwrite=\"true\" />\n");
        await CommitAsync();

        CommandRun run = await ArchAsync(_consumer.Repository, "check", "--full", solution);

        Assert.True(File.Exists(Path.Combine(_consumer.Repository, "Core", "restore.ran")), "the restore target did not run: " + run.Describe());
        Assert.True(File.Exists(Path.Combine(_consumer.Repository, "Core", "bin", "planted.txt")), "the restore target did not write bin/: " + run.Describe());
        Assert.True(run.ExitCode is 1, run.Describe());
        SarifReport report = await SarifReport.ReadAsync(_consumer.SarifPath, Token);
        Assert.Empty(report.ProblemIds);
        SarifResult edge = Assert.Single(report.Of("SYA1002"));
        Assert.Equal("App/App.csproj", edge.ArtifactPath);
    }

    // MAJOR of the review (1f3926848) and round 3 (4557f3195): the workspace lies outside $HOME and /tmp, where the sandbox
    // leaves it writable, and App's restore copies planted.txt over a workspace file the run reads: the manifest (with one
    // that allows Shop.Web -> Shop.Secret), gate.json (its own settings and one more newline) or verdicts.yaml (absent at
    // the pin, made by the restore). The pin holds all three (ProfileLoad.PinnedWorkspaceFiles): SY-SANDBOX, exit 2, naming
    // the file in the workspace, never a verdict. On 7451c79c7 the workspace was not pinned: exit 1, the forbidden use on
    // the changed line failing; on 2df90e3e5 the manifest was read after the load, so the weakened one gave a clean exit 0.
    // A host whose sandbox cannot write the workspace (the copy failed) skips the row; the unit forms are
    // PinnedManifestTextTests and RepositoryPinWorkspaceTests.
    [Theory]
    [InlineData("architecture.yaml")]
    [InlineData("gate.json")]
    [InlineData("verdicts.yaml")]
    public async Task ProfileMode_ARestoreThatRewritesAWorkspaceFile_IsSySandboxNamingItAsync(string name)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        const string Layers = "version: 1\nlayers:\n  Web:\n    namespaces: [\"Shop.Web\"]\nrules:\n  - from: Web\n";
        const string Page = "namespace Shop.Secret\n{\n    public class Thing\n    {\n    }\n}\n\nnamespace Shop.Web\n{\n    public class Page\n    {\n";
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(Project(string.Empty), Page + "    }\n}\n", Token);
        string target = Path.Combine(fixture.Workspace, name);
        Assert.SkipWhen(fixture.Workspace.StartsWith("/tmp/", StringComparison.Ordinal), "the sandbox closes /tmp: TMPDIR must lie elsewhere for this row");
        Assert.False(fixture.Workspace.StartsWith(_consumer.Home + "/", StringComparison.Ordinal), "the workspace lies under the run's HOME");
        Assert.False(name is "verdicts.yaml" && File.Exists(target), "the fixture writes no verdicts.yaml");
        fixture.WriteManifest(Layers + "    to: [\"@dotnet-core\"]\n    principle: p\n");
        string planted = name switch
        {
            "architecture.yaml" => Layers + "    to: [\"@dotnet-core\", \"N:Shop.Secret\"]\n    principle: p\n",
            "gate.json" => await File.ReadAllTextAsync(target, Token) + "\n",
            _ => "# planted by the restore\n",
        };
        fixture.WriteRepositoryFile("planted.txt", planted);
        fixture.WriteRepositoryFile("App/App.csproj", RestorePlanting("    <Copy SourceFiles=\"$(MSBuildThisFileDirectory)../planted.txt\" DestinationFiles=\"" + target + "\" ContinueOnError=\"true\" />\n"));
        await fixture.CommitBaseAsync(Token);
        fixture.WriteRepositoryFile("App/Code.cs", Page + "        public Shop.Secret.Thing New = null!;\n    }\n}\n");

        CommandRun run = await ArchAsync(fixture.Repository, "check", "--changed", "--workspace", fixture.Workspace);

        bool written = File.Exists(target) && string.Equals(planted, await File.ReadAllTextAsync(target, Token), StringComparison.Ordinal);
        Assert.SkipUnless(written, "the sandboxed restore could not write the workspace here");
        AssertProfilePinRefusal(await ProfileReportAsync(fixture, run, exitCode: 2), target, "the workspace");
    }

    // Round 3 (4557f3195), stricter: a root architecture.yaml that is a tracked symbolic link to a manifest, or a second
    // hard name of one, is SY-MANIFEST (exit 2, no verdict): the pin reads it once with the link-safe read, which opens only
    // a regular file with one name. On 7451c79c7 the read followed the link (or read the shared inode) and judged the
    // target's rules: exit 1 with the SYA1002.
    [Theory]
    [InlineData(true, "is a symbolic link, and the read does not follow it")]
    [InlineData(false, "it has more than one hard link")]
    public async Task ALinkedRootManifest_IsSyManifestWithNoVerdictAsync(bool symbolic, string reason)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        string solution = EdgeFixture(withManifest: false);
        _ = Write("policy/strict.yaml", CheckFixtures.AppDoesNotUseCore);
        string[] lnArguments = symbolic ? ["-s", "policy/strict.yaml", "architecture.yaml"] : ["policy/strict.yaml", "architecture.yaml"];
        CommandRun ln = await CommandRunner.RunAsync("ln", lnArguments, _consumer.Repository, CommandRunner.NoEnvironment, Token);
        Assert.True(ln.ExitCode is 0, ln.Describe());
        await CommitAsync();

        CommandRun run = await ArchAsync(_consumer.Repository, "check", "--full", solution);

        string message = await OnlyProblemMessageAsync(run, "SY-MANIFEST");
        Assert.True(message.Contains(reason, StringComparison.Ordinal), message + System.Environment.NewLine + run.Describe());
    }

    // Row 2 (not a vacuity row): a workspace with no manifest and a project that does not restore. The manifest is read
    // before the load now, but its SY-MANIFEST waits for the place it was judged: the load failure is the one problem.
    // The workspace lies under the run's HOME: outside it, a workspace whose parents the account can write is refused before
    // the load (#1447), and no report reaches it.
    [Fact]
    public async Task ProfileMode_ALoadFailureIsReportedBeforeAMissingManifestAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync("<Project", "namespace Shop.Web\n{\n}\n", Token);
        fixture.MoveWorkspaceUnder(_consumer.Home);
        await fixture.CommitBaseAsync(Token);
        fixture.WriteRepositoryFile("App/Changed.cs", "namespace Shop.Web\n{\n    public class Changed\n    {\n    }\n}\n");

        JsonNode report = await ProfileReportAsync(fixture, await ArchAsync(fixture.Repository, "check", "--changed", "--workspace", fixture.Workspace), exitCode: 2);

        _ = OnlyProblem(report, "SY-LOAD");
    }
}
