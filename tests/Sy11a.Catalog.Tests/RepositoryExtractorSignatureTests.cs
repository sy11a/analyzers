using Sy11a.Catalog.Cli;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// The corpus archive (#893 sweep row 29a): a tree whose <c>.gitattributes</c> marks a file <c>export-subst</c> with
/// <c>$Format:%G?$</c>, at a commit with a forged <c>gpgsig</c>, in a repository whose config names its own
/// <c>gpg.program</c>, runs no verifier through <see cref="RepositoryExtractor.ExtractRepoAsync"/>; the archive is still
/// written, the placeholder answers <c>N</c>. The control shows the plain <c>git archive</c> runs it. Real git, no network;
/// Unix only. The console is process wide, so the class shares its collection.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class RepositoryExtractorSignatureTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _temp.Dispose();

    private async Task<(string Repository, string Signed, string Marker)> CreateAsync()
    {
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_temp.Path, "corpus", Token);
        await File.WriteAllTextAsync(Path.Combine(repository, "v.txt"), "$Format:%G? %H$\n", Token);
        await File.WriteAllTextAsync(Path.Combine(repository, ".gitattributes"), "v.txt export-subst\n", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "add", "v.txt", ".gitattributes");
        _ = await HostileRepository.SetUpAsync(repository, Token, "commit", "--quiet", "-m", "subst");
        string head = await HostileRepository.SetUpAsync(repository, Token, "rev-parse", "HEAD");
        string signed = await HostileRepository.WriteSignedCommitAsync(repository, head, head, ssh: false, "signed", Token);
        (string gpg, string marker) = await HostileRepository.MarkerScriptAsync(_temp.Path, "gpg", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "gpg.program", gpg);
        return (repository, signed, marker);
    }

    [Fact]
    public async Task Control_APlainArchiveRunsTheConfiguredGpgProgramAsync()
    {
        (string repository, string signed, string marker) = await CreateAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["-C", repository, "archive", "--format=tar", signed], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task ExtractRepoRunsNoGpgProgramAndStillWritesTheTreeAsync()
    {
        (string repository, string signed, string marker) = await CreateAsync();
        string copyRoot = Directory.CreateDirectory(_temp.Combine("copy")).FullName;
        TextWriter previous = Console.Error;
        await using StringWriter error = new();
        int exitCode;
        Console.SetError(error);
        try
        {
            exitCode = await RepositoryExtractor.ExtractRepoAsync(new CorpusRepositoryEntry(Name: "corpus", Path: repository), signed, copyRoot, gitDirectory: null, Token);
        }
        finally
        {
            Console.SetError(previous);
        }

        Assert.True(exitCode is 0, error.ToString());
        Assert.Equal("N " + signed + "\n", await File.ReadAllTextAsync(Path.Combine(copyRoot, "v.txt"), Token));
        Assert.Equal("a\n", await File.ReadAllTextAsync(Path.Combine(copyRoot, "a.txt"), Token));
        Assert.False(File.Exists(marker), "the corpus archive ran gpg.program");
    }
}
