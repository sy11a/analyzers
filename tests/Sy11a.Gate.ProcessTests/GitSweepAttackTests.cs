using Sy11a.Gate.Affected;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The #893 class sweep, on the real-index reads of <see cref="GitChanges"/>: a hostile repository's config or hooks cannot
/// make the gate's git run a command. Each row is shown hostile first by its control (the plain git, with the exact arguments
/// of the production call, does run the marker command), then the production entry point leaves no marker and answers as it
/// would for a harmless repository. Rows: the <c>post-index-change</c> hook on a stat-dirty file (in <c>.git/hooks</c> and
/// through a <c>core.hooksPath</c> of the config); <c>log.showSignature</c> with a forged PGP or SSH <c>gpgsig</c> on the
/// coupling log and the commit log; <c>diff.submodule=diff</c> with the submodule's <c>diff.external</c>;
/// <c>submodule.&lt;name&gt;.ignore=none</c> with the submodule's clean filter. The negative controls pin the keys the sweep
/// found unreachable. Real git, no network; Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitSweepAttackTests : IDisposable
{
    // The arguments of Arch's CheckCouplingLog and of Sy11a.Git's GitCliReader.CommitsAsync log read.
    private static readonly string[] _couplingLog = ["log", "--no-renames", "--numstat", "--format=commit:%H"];

    private const string CommitLogFormat = "--format=%H%x00%P%x00%B%x1e";

    private readonly ProcessStateScope _state = new();

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-sweep-").FullName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    // Row 1: the post-index-change hook, a stat-dirty a.txt and a real change in b.txt.

    private async Task<(string Repository, string Commit, string Marker)> CreateHookedAsync(bool throughHooksPath)
    {
        (string repository, string commit) = await HostileRepository.CreateCommittedAsync(_base, "hooked", Token);
        (string script, string marker) = await HostileRepository.MarkerScriptAsync(_base, "post-index-change", Token, exitCode: 0);
        string hooks = throughHooksPath ? Path.Combine(_base, "hooks") : Path.Combine(repository, ".git", "hooks");
        _ = Directory.CreateDirectory(hooks);
        string hook = Path.Combine(hooks, "post-index-change");
        File.Copy(script, hook, overwrite: true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        if (throughHooksPath)
        {
            _ = await HostileRepository.SetUpAsync(repository, Token, "config", "core.hooksPath", hooks);
        }

        await File.WriteAllTextAsync(Path.Combine(repository, "b.txt"), "b\nchanged\n", Token);
        HostileRepository.MakeStatDirty(repository, "a.txt");
        return (repository, commit, marker);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Control_APlainDiffNameOnlyOnAStatDirtyFileRunsThePostIndexChangeHookAsync(bool throughHooksPath)
    {
        (string repository, string commit, string marker) = await CreateHookedAsync(throughHooksPath);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["diff", "--name-only", "--no-renames", "-z", commit], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetAsyncNeverRunsThePostIndexChangeHookAsync(bool throughHooksPath)
    {
        (string repository, _, string marker) = await CreateHookedAsync(throughHooksPath);

        ChangeSet changes = await GitChanges.GetAsync(repository, "HEAD", Token);

        Assert.Equal(["b.txt"], changes.ChangedFiles, StringComparer.Ordinal);
        Assert.False(File.Exists(marker), "the gate's diff --name-only ran the post-index-change hook");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetChangedLinesNeverRunsThePostIndexChangeHookAsync(bool throughHooksPath)
    {
        (string repository, string commit, string marker) = await CreateHookedAsync(throughHooksPath);

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(repository, commit, detectRenames: false, Token);

        Assert.Equal(["b.txt"], lines.Files.Keys, StringComparer.Ordinal);
        Assert.True(lines.Touches("b.txt", 2, 2));
        Assert.False(File.Exists(marker), "the gate's diff -U0 ran the post-index-change hook");
    }

    // Row 2: log.showSignature with a forged gpgsig, PGP and SSH.

    private async Task<(string Repository, string Base, string Head, string GpgMarker, string SshMarker)> CreateSignedAsync()
    {
        (string repository, string commit) = await HostileRepository.CreateCommittedAsync(_base, "signed", Token);
        string pgp = await HostileRepository.WriteSignedCommitAsync(repository, commit, commit, ssh: false, "pgp-signed", Token);
        string head = await HostileRepository.WriteSignedCommitAsync(repository, commit, pgp, ssh: true, "ssh-signed", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "update-ref", "refs/heads/main", head);
        (string gpg, string gpgMarker) = await HostileRepository.MarkerScriptAsync(_base, "gpg", Token);
        (string ssh, string sshMarker) = await HostileRepository.MarkerScriptAsync(_base, "gpg-ssh", Token);
        await HostileRepository.ArmSignatureVerifiersAsync(repository, gpg, ssh, Token);
        return (repository, commit, head, gpgMarker, sshMarker);
    }

    [Fact]
    public async Task Control_APlainLogRunsBothSignatureVerifiersAsync()
    {
        (string repository, string baseSha, string head, string gpgMarker, string sshMarker) = await CreateSignedAsync();

        FixtureGitRun coupling = await HostileRepository.RunAsync(repository, _couplingLog, Token);
        FixtureGitRun commits = await HostileRepository.RunAsync(repository, ["log", CommitLogFormat, "--reverse", baseSha + ".." + head], Token);

        Assert.True(File.Exists(gpgMarker), "gpg.program did not run: " + coupling.Describe() + commits.Describe());
        Assert.True(File.Exists(sshMarker), "gpg.ssh.program did not run: " + coupling.Describe() + commits.Describe());
    }

    [Fact]
    public async Task TheCouplingLogNeverRunsASignatureVerifierAsync()
    {
        (string repository, _, string head, string gpgMarker, string sshMarker) = await CreateSignedAsync();

        string output = await GitChanges.RunGitAsync(repository, _couplingLog, hint: string.Empty, tempIndex: null, Token);

        Assert.Contains("commit:" + head, output, StringComparison.Ordinal);
        Assert.DoesNotContain("Signature", output, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(gpgMarker), "the gate's log ran gpg.program");
        Assert.False(File.Exists(sshMarker), "the gate's log ran gpg.ssh.program");
    }

    [Fact]
    public async Task TheCommitLogNeverRunsASignatureVerifierAsync()
    {
        (string repository, string baseSha, string head, string gpgMarker, string sshMarker) = await CreateSignedAsync();

        string output = await GitChanges.RunGitAsync(repository, ["log", CommitLogFormat, "--reverse", baseSha + ".." + head], hint: string.Empty, tempIndex: null, Token);

        string[] records = [.. output.Split('\x1e').Select(record => record.Trim('\n')).Where(record => record.Length > 0)];
        Assert.Equal(2, records.Length);
        Assert.StartsWith(head + "\0", records[1], StringComparison.Ordinal);
        Assert.False(File.Exists(gpgMarker), "the gate's log ran gpg.program");
        Assert.False(File.Exists(sshMarker), "the gate's log ran gpg.ssh.program");
    }

    // Rows 3 and 4: a submodule.

    private async Task<(string Parent, string Base, string Submodule)> CreateWithSubmoduleAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the hostile fixtures plant shell commands");
        string source = Path.Combine(_base, "sub-source");
        _ = Directory.CreateDirectory(source);
        _ = await HostileRepository.SetUpAsync(source, Token, "init", "--quiet", "--initial-branch=main");
        await File.WriteAllTextAsync(Path.Combine(source, "s.txt"), "s\n", Token);
        _ = await HostileRepository.SetUpAsync(source, Token, "add", "s.txt");
        _ = await HostileRepository.SetUpAsync(source, Token, "commit", "--quiet", "-m", "s");

        (string parent, _) = await HostileRepository.CreateCommittedAsync(_base, "parent", Token);
        _ = await HostileRepository.SetUpAsync(parent, Token, "-c", "protocol.file.allow=always", "submodule", "add", "--quiet", source, "sub");
        _ = await HostileRepository.SetUpAsync(parent, Token, "commit", "--quiet", "-m", "with sub");
        string baseSha = await HostileRepository.SetUpAsync(parent, Token, "rev-parse", "HEAD");
        return (parent, baseSha, Path.Combine(parent, "sub"));
    }

    // Row 3: the submodule moved to a new commit and is dirty; diff.submodule=diff in the parent, diff.external in the sub.
    private async Task<(string Parent, string Base, string Marker)> CreateSubmoduleDiffAsync()
    {
        (string parent, string baseSha, string submodule) = await CreateWithSubmoduleAsync();
        await File.WriteAllTextAsync(Path.Combine(submodule, "t.txt"), "t\n", Token);
        _ = await HostileRepository.SetUpAsync(submodule, Token, "add", "t.txt");
        _ = await HostileRepository.SetUpAsync(submodule, Token, "commit", "--quiet", "-m", "t");
        await File.WriteAllTextAsync(Path.Combine(submodule, "s.txt"), "dirty\n", Token);
        await File.WriteAllTextAsync(Path.Combine(parent, "b.txt"), "b\nchanged\n", Token);
        (string script, string marker) = await HostileRepository.MarkerScriptAsync(_base, "sub-diff-external", Token);
        _ = await HostileRepository.SetUpAsync(parent, Token, "config", "diff.submodule", "diff");
        _ = await HostileRepository.SetUpAsync(submodule, Token, "config", "diff.external", script);
        return (parent, baseSha, marker);
    }

    [Fact]
    public async Task Control_APlainPatchDiffRunsTheSubmodulesExternalDiffAsync()
    {
        (string parent, string baseSha, string marker) = await CreateSubmoduleDiffAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(
            parent,
            ["-c", "core.quotePath=false", "diff", "-U0", "--no-renames", "--no-color", "--no-ext-diff", "--no-textconv", "--no-relative", "--src-prefix=a/", "--dst-prefix=b/", baseSha],
            Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task GetChangedLinesNeverRunsTheSubmodulesExternalDiffAsync()
    {
        (string parent, string baseSha, string marker) = await CreateSubmoduleDiffAsync();

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(parent, baseSha, detectRenames: false, Token);

        Assert.True(lines.Touches("b.txt", 2, 2));
        Assert.False(File.Exists(marker), "the gate's diff ran the submodule's diff.external");
    }

    [Fact]
    public async Task GetChangedLinesThroughTheTempIndexNeverRunsTheSubmodulesExternalDiffAsync()
    {
        (string parent, string baseSha, string marker) = await CreateSubmoduleDiffAsync();
        string temp = Directory.CreateDirectory(Path.Combine(_base, "temp-index")).FullName;

        ChangedLines lines = await GitChanges.GetChangedLinesThroughTempIndexAsync(parent, baseSha, temp, Token);

        Assert.True(lines.Touches("b.txt", 2, 2));
        Assert.False(File.Exists(marker), "the gate's temp-index diff ran the submodule's diff.external");
    }

    // Row 4: the submodule at its recorded commit with a modified file; the parent says submodule.sub.ignore=none, the sub
    // has a clean filter on every path.
    private async Task<(string Parent, string Marker)> CreateIgnoreNoneAsync()
    {
        (string parent, _, string submodule) = await CreateWithSubmoduleAsync();
        (string script, string marker) = await HostileRepository.MarkerScriptAsync(_base, "sub-clean", Token);
        string subGitDirectory = await HostileRepository.SetUpAsync(submodule, Token, "rev-parse", "--absolute-git-dir");
        _ = Directory.CreateDirectory(Path.Combine(subGitDirectory, "info"));
        await File.WriteAllTextAsync(Path.Combine(subGitDirectory, "info", "attributes"), "* filter=x\n", Token);
        _ = await HostileRepository.SetUpAsync(submodule, Token, "config", "filter.x.clean", script);
        _ = await HostileRepository.SetUpAsync(parent, Token, "config", "submodule.sub.ignore", "none");

        // Same size, another mtime: the status child can tell the file apart only by hashing it, through the filter.
        await File.WriteAllTextAsync(Path.Combine(submodule, "s.txt"), "t\n", Token);
        HostileRepository.MakeStatDirty(submodule, "s.txt");
        await File.WriteAllTextAsync(Path.Combine(parent, "b.txt"), "b\nchanged\n", Token);
        return (parent, marker);
    }

    [Fact]
    public async Task Control_APlainDiffNameOnlyRunsTheSubmodulesCleanFilterAsync()
    {
        (string parent, string marker) = await CreateIgnoreNoneAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(parent, ["diff", "--name-only", "--no-renames", "-z", "HEAD"], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task Control_TheConfigDefaultIgnoreSubmodulesDirtyDoesNotHoldAgainstIgnoreNoneAsync()
    {
        // The reason the gate passes the flag and not -c diff.ignoreSubmodules=dirty.
        (string parent, string marker) = await CreateIgnoreNoneAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(
            parent,
            ["-c", "diff.ignoreSubmodules=dirty", "diff", "--name-only", "--no-renames", "-z", "HEAD"],
            Token);

        Assert.True(File.Exists(marker), "submodule.<name>.ignore=none no longer beats the config default: " + run.Describe());
    }

    [Fact]
    public async Task GetAsyncNeverRunsTheSubmodulesCleanFilterAsync()
    {
        (string parent, string marker) = await CreateIgnoreNoneAsync();

        ChangeSet changes = await GitChanges.GetAsync(parent, "HEAD", Token);

        Assert.Equal(["b.txt"], changes.ChangedFiles, StringComparer.Ordinal);
        Assert.False(File.Exists(marker), "the gate's diff --name-only ran the submodule's clean filter");
    }

    // Row 8: negative controls. The keys the sweep found unreachable stay unreachable through the gate.

    private async Task<(string Repository, string Commit, string[] Markers)> CreateDiffDriversAsync()
    {
        (string repository, string commit) = await HostileRepository.CreateCommittedAsync(_base, "drivers", Token);
        (string external, string externalMarker) = await HostileRepository.MarkerScriptAsync(_base, "diff-external", Token);
        (string textconv, string textconvMarker) = await HostileRepository.MarkerScriptAsync(_base, "diff-textconv", Token);
        (string pager, string pagerMarker) = await HostileRepository.MarkerScriptAsync(_base, "pager", Token);
        (string logPager, string logPagerMarker) = await HostileRepository.MarkerScriptAsync(_base, "pager-log", Token);
        await File.WriteAllTextAsync(Path.Combine(repository, ".git", "info", "attributes"), "* diff=evil\n", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "diff.external", external);
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "diff.evil.textconv", textconv);
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "core.pager", pager);
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "pager.log", logPager);
        await File.WriteAllTextAsync(Path.Combine(repository, "b.txt"), "b\nchanged\n", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "commit", "--quiet", "-am", "two");
        await File.WriteAllTextAsync(Path.Combine(repository, "a.txt"), "a\nchanged\n", Token);
        return (repository, commit, [externalMarker, textconvMarker, pagerMarker, logPagerMarker]);
    }

    [Fact]
    public async Task NegativeControl_DiffDriversAndPagersNeverRunOnTheNameAndStatReadsAsync()
    {
        (string repository, string commit, string[] markers) = await CreateDiffDriversAsync();

        string nameOnly = await GitChanges.RunGitAsync(repository, ["diff", "--name-only", "--no-renames", "-z", commit], hint: string.Empty, tempIndex: null, Token);
        string nameStatus = await GitChanges.RunGitAsync(repository, ["diff", "--name-status", "--no-renames", "-z", commit, "HEAD"], hint: string.Empty, tempIndex: null, Token);
        string numstat = await GitChanges.RunGitAsync(repository, _couplingLog, hint: string.Empty, tempIndex: null, Token);
        ChangeSet changes = await GitChanges.GetAsync(repository, commit, Token);

        Assert.Contains("a.txt", nameOnly, StringComparison.Ordinal);
        Assert.Contains("b.txt", nameStatus, StringComparison.Ordinal);
        Assert.Contains("b.txt", numstat, StringComparison.Ordinal);
        Assert.Equal(["a.txt", "b.txt"], changes.ChangedFiles, StringComparer.Ordinal);
        Assert.All(markers, marker => Assert.False(File.Exists(marker), Path.GetFileName(marker)));
    }
}
