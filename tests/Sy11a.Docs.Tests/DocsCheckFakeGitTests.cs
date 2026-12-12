using Sy11a.Gate.GitProcess;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Docs.Tests;

/// <summary>
/// <c>sy11a-docs check --full</c> in this process against a fake git planted as the first entry of the <c>PATH</c>. The fake
/// git is a user-owned script, which the ownership check of git (#1042) refuses, and a child process cannot carry the
/// ownership seam: so the run is in this process, the seam answers the fake git as root-owned, and the <c>PATH</c> (process
/// wide) and the seam are put back when the row ends. The class shares the collection nothing else runs beside.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class DocsCheckFakeGitTests : IDisposable
{
    private readonly string? _path = Environment.GetEnvironmentVariable("PATH");

    public void Dispose()
    {
        SandboxProgramTrust.OwnershipRead = null;
        Environment.SetEnvironmentVariable("PATH", _path);
    }

    // The script of the fake git of the parse row: it names the root of the repository and prints an entry of the index in no
    // known form — a record without the tab that separates the header of an entry from its path.
    private static string FakeGitScript(string root)
    {
        return $$"""
            #!/bin/sh
            case "$*" in
            *rev-parse*) printf '%s\n' '{{root}}' ;;
            *ls-files*) printf '%s' '100644 0123456789abcdef0123456789abcdef01234567 0' ;;
            *) echo 'fatal: the fake git knows no such command' >&2; exit 128 ;;
            esac
            """;
    }

    // A repository whose root git names but whose index git prints in no known form (#834): the run names the failure of the
    // parse, the SARIF is the default one under the root git named and the run stops with exit 2.
    //
    // A real git cannot print an entry in no known form, so the row plants a fake git that answers the listing of the index
    // with one.
    [Fact]
    public async Task ARepositoryWhoseIndexGitPrintsInNoKnownFormExitsTwoWithSyGitAndWritesTheSarifUnderTheRootAsync()
    {
        // The fake git is a shell script, so the row runs on Unix only.
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the fake git is a shell script");
        using TempDirectory baseDirectory = new();
        string root = baseDirectory.Combine("repo");
        string bin = baseDirectory.Combine("bin");
        _ = Directory.CreateDirectory(Path.Combine(root, ".git"));
        _ = await PlantedGit.PlantAsync(bin, FakeGitScript(root), TestContext.Current.CancellationToken);

        // The fake git is the first entry of the PATH, so the run finds it and no other git.
        Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + _path);
        SandboxProgramTrust.OwnershipRead = static _ => (Uid: 0u, Mode: 0u);

        DocsRun run = await DocsRun.RunAsync("check", "--full", root);

        // The problem names the entry git printed in no known form, not the root that is unknown.
        run.AssertFailed("sy11a-docs: SY-GIT: The index of the repository holds an entry git printed in no known form: ");
        Assert.DoesNotContain("the root of the repository is unknown", run.Output, StringComparison.Ordinal);
        Assert.StartsWith(root, run.DefaultSarifPath(), StringComparison.Ordinal);
        run.AssertErrorSarif("SY-GIT");
    }
}
