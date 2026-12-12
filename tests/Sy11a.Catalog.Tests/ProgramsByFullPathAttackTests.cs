using System.Diagnostics;
using System.Runtime.Versioning;
using Sy11a.Catalog.Cli;
using Sy11a.Gate.GitProcess;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// The catalog starts tar and dotnet by resolved full path, never by name (#951): the extraction's tar runs in the copy of the
/// repository under check, and the audit build's dotnet runs in it too, so a <c>tar</c> or <c>dotnet</c> committed there and
/// reached through an in-copy, empty or relative PATH entry must never start. Each row plants a hostile script that leaves a
/// marker, puts its directory first on the process PATH and calls the production entry point; the control starts the bare name
/// and shows the fixture is hostile. With no trusted tar the extraction fails closed with its message. Real git and dotnet,
/// no network. The PATH, the current directory and the console are process wide and are put back.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[SupportedOSPlatform("linux")]
public sealed class ProgramsByFullPathAttackTests : IDisposable
{
    private const string TarNotFound = "tar was not found on a trusted PATH entry outside the repository";

    private readonly TempDirectory _temp = new();

    private readonly string? _hostPath = Environment.GetEnvironmentVariable("PATH");

    private readonly string _currentDirectory = Directory.GetCurrentDirectory();

    // The git-only PATH directory lives outside _temp: the copy-bin row runs with the cwd at _temp.Path, and GitExecutable
    // drops a PATH entry at or below the current directory (SafeDirectoryOn), so a directory under _temp is never trusted.
    private readonly List<string> _extraDirectories = [];

    public static TheoryData<string> Entries => ["copy-bin", "empty", "relative"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Copy => _temp.Combine("copy");

    private string Marker => _temp.Combine("hostile-ran");

    public void Dispose()
    {
        OwnershipReadSeam.Reset();
        Directory.SetCurrentDirectory(_currentDirectory);
        Environment.SetEnvironmentVariable("PATH", _hostPath);
        foreach (string directory in _extraDirectories)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        _temp.Dispose();
    }

    private static async Task PlantHostileAsync(string directory, string name, string marker)
    {
        _ = Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        await File.WriteAllTextAsync(path, "#!/bin/sh\n: > '" + marker + "'\nexit 0\n", Token);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // The copy root, the hostile program where the entry leads, the current directory the entry needs, and the PATH: the
    // entry first, then `tail` (the host's own PATH, or a directory holding only git, or nothing).
    private async Task ArrangeAsync(string program, string entryKind, string? tail)
    {
        _ = Directory.CreateDirectory(Copy);
        bool inBin = !string.Equals(entryKind, "empty", StringComparison.Ordinal);
        await PlantHostileAsync(inBin ? Path.Combine(Copy, "bin") : Copy, program, Marker);
        string entry = entryKind switch
        {
            "copy-bin" => Path.Combine(Copy, "bin"),
            "empty" => string.Empty,
            _ => "bin",
        };
        Directory.SetCurrentDirectory(string.Equals(entryKind, "copy-bin", StringComparison.Ordinal) ? _temp.Path : Copy);
        Environment.SetEnvironmentVariable("PATH", tail is null ? entry : entry + Path.PathSeparator + tail);
    }

    // A directory that holds nothing but git, to be the whole trusted PATH of the "no tar" rows: the extraction needs git
    // first. The directory sits OUTSIDE _temp (the copy-bin row's cwd is _temp.Path, and GitExecutable drops a PATH entry
    // at or below the current directory — that, not the symlink, is why the resolve used to answer null), and its git is a
    // small exec wrapper to the real one, not a link: no link resolution is involved in the entry at all.
    private string GitOnlyDirectory()
    {
        string git = GitExecutable.Resolve() ?? throw new InvalidOperationException("git is not on the PATH");
        string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sy11a-git-only-" + Guid.NewGuid().ToString("N"))).FullName;
        _extraDirectories.Add(directory);
        string wrapper = Path.Combine(directory, "git");
        File.WriteAllText(wrapper, "#!/bin/sh\nexec '" + git + "' \"$@\"\n");
        File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        // The wrapper is a user-owned script, which the ownership check of git (#1042) refuses: the seam answers it as
        // root-owned, so the "no tar" rows keep pinning the missing tar, and nothing else.
        OwnershipReadSeam.SetRootOwned();
        return directory;
    }

    // `env name` does the plain execvp PATH lookup by name; Process.Start with a bare name would search Environment.ProcessPath's directory first, where the muxer's real dotnet wins.
    private static async Task StartBareAsync(string name, string workingDirectory)
    {
        string env = File.Exists("/usr/bin/env") ? "/usr/bin/env" : "/bin/env";
        ProcessStartInfo startInfo = new(env)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(name);
        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("the bare name did not start");
        await process.WaitForExitAsync(Token);
    }

    // The corpus of a row is the fixture repository, built with the host PATH before the row narrows it.
    private async Task<(int ExitCode, string Error)> ExtractAsync((string Repository, string Commit) corpus)
    {
        (string repository, string commit) = corpus;
        TextWriter previous = Console.Error;
        await using StringWriter error = new();
        Console.SetError(error);
        try
        {
            int exitCode = await RepositoryExtractor.ExtractRepoAsync(new CorpusRepositoryEntry(Name: "corpus", Path: repository), commit, Copy, gitDirectory: null, Token);
            return (exitCode, error.ToString());
        }
        finally
        {
            Console.SetError(previous);
        }
    }

    [Theory]
    [InlineData("tar", "copy-bin")]
    [InlineData("tar", "empty")]
    [InlineData("tar", "relative")]
    [InlineData("dotnet", "copy-bin")]
    [InlineData("dotnet", "empty")]
    [InlineData("dotnet", "relative")]
    public async Task Control_TheBareNameStartsTheHostileProgramAsync(string program, string entryKind)
    {
        await ArrangeAsync(program, entryKind, _hostPath);

        await StartBareAsync(program, Copy);

        Assert.True(File.Exists(Marker), "the fixture is not hostile: the bare name did not find the planted " + program);
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task Extraction_StartsNoHostileTar_AndExtractsTheBlobsAsync(string entryKind)
    {
        (string, string) corpus = await HostileRepository.CreateCommittedAsync(_temp.Path, "corpus", Token);
        await ArrangeAsync("tar", entryKind, _hostPath);

        (int exitCode, string error) = await ExtractAsync(corpus);

        Assert.False(File.Exists(Marker), "the extraction ran the tar of the copy");
        Assert.True(exitCode is 0, error);
        Assert.Equal("a\n", await File.ReadAllTextAsync(Path.Combine(Copy, "a.txt"), Token));
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task Extraction_WithNoTrustedTar_FailsClosedAndStartsNoHostileOneAsync(string entryKind)
    {
        (string, string) corpus = await HostileRepository.CreateCommittedAsync(_temp.Path, "corpus", Token);
        await ArrangeAsync("tar", entryKind, GitOnlyDirectory());

        (int exitCode, string error) = await ExtractAsync(corpus);

        Assert.False(File.Exists(Marker), "the extraction ran the tar of the copy");
        Assert.Equal(-1, exitCode);
        Assert.Contains(TarNotFound, error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Copy, "a.txt")), "nothing is extracted without a trusted tar");
    }

    // #979: a tar planted in a user-owned directory the PATH trusts (#951's sense) is refused by the ownership check, like
    // the bwrap plant of #961: a fake tar would run where the catalog extracts an archive, with the extractor's privileges.
    // The extraction fails closed with the refusal text - the plant's directory, the violated condition and the program's
    // own noun - never the not-found message, and the plant never starts. The plant sits in a directory outside _temp (the
    // cwd is _temp.Path, and an entry at or below it is dropped by the PATH rules before the ownership check could speak),
    // ahead of the host's own PATH, which still holds the real git and a clean tar.
    [Fact]
    public async Task Extraction_WithAUserOwnedTarOnATrustedPathEntry_FailsClosedWithTheRefusalTextAsync()
    {
        (string, string) corpus = await HostileRepository.CreateCommittedAsync(_temp.Path, "corpus", Token);
        string bin = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sy11a-979-tar-" + Guid.NewGuid().ToString("N"))).FullName;
        _extraDirectories.Add(bin);
        await PlantHostileAsync(bin, "tar", Marker);
        _ = Directory.CreateDirectory(Copy);
        Directory.SetCurrentDirectory(_temp.Path);
        Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + _hostPath);

        (int exitCode, string error) = await ExtractAsync(corpus);

        Assert.False(File.Exists(Marker), "the extraction ran the planted tar");
        Assert.Equal(-1, exitCode);
        Assert.Contains(bin, error, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", error, StringComparison.Ordinal);
        Assert.Contains("tar executable", error, StringComparison.Ordinal);
        Assert.DoesNotContain(TarNotFound, error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Copy, "a.txt")), "nothing is extracted by a refused tar");
    }

    // #1042: the same refusal for git, the first program the extraction starts (`git archive`): a git planted in a user-owned
    // directory the PATH trusts is refused by the ownership check, and the extraction fails closed with the refusal text - the
    // plant's directory, the violated condition and the noun "git executable" - and the plant never starts. The real
    // ownership read runs here (no seam): the plant's directory is the test user's own. The plant sits outside _temp, ahead
    // of the host's PATH, which still holds the real git and tar.
    [Fact]
    public async Task Extraction_WithAUserOwnedGitOnATrustedPathEntry_FailsClosedWithTheRefusalTextAsync()
    {
        (string, string) corpus = await HostileRepository.CreateCommittedAsync(_temp.Path, "corpus", Token);
        string bin = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sy11a-1042-git-" + Guid.NewGuid().ToString("N"))).FullName;
        _extraDirectories.Add(bin);
        await PlantHostileAsync(bin, "git", Marker);
        _ = Directory.CreateDirectory(Copy);
        Directory.SetCurrentDirectory(_temp.Path);
        Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + _hostPath);

        (int exitCode, string error) = await ExtractAsync(corpus);

        Assert.False(File.Exists(Marker), "the extraction ran the planted git");
        Assert.Equal(-1, exitCode);
        Assert.Contains(bin, error, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", error, StringComparison.Ordinal);
        Assert.Contains("git executable", error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Copy, "a.txt")), "nothing is extracted by a refused git");
    }

    // The analyzer-list probe starts dotnet twice (`--version`, then `msbuild`) from one DotnetHost.Resolve, the runtime's own
    // dotnet, never a PATH lookup (#951). A planted dotnet reached through an in-copy, empty or relative entry leaves its marker
    // if started; and were it the `--version` start it would print nothing, which the probe rejects as an empty version — so a
    // real SDK version and the stand-in project's analyzer both coming back also show the msbuild start was the host's.
    // The row discriminates under an apphost (the test host started by its own executable): a plain `dotnet` host would answer
    // the same version either way, so the version alone proves nothing - what the row proves is that the PLANT never ran.
    [Theory]
    [MemberData(nameof(Entries))]
    public async Task AnalyzerListProbe_StartsTheHostDotnetTwice_NeverTheOneOfTheCopyAsync(string entryKind)
    {
        string probe = _temp.WriteFile(
            "probe.proj",
            """
            <Project>
              <Target Name="Restore" />
              <Target Name="ResolveReferences">
                <ItemGroup><Analyzer Include="/analyzers/Some.Analyzers.dll" /></ItemGroup>
              </Target>
            </Project>
            """);
        await ArrangeAsync("dotnet", entryKind, _hostPath);

        Sy11a.Catalog.Analysis.AnalyzerListProbeResult result = await Sy11a.Catalog.Analysis.AnalyzerListProbe.RunAsync(probe, Copy, Token);

        Assert.False(File.Exists(Marker), "the analyzer-list probe ran the dotnet of the copy");
        Assert.Equal(["/analyzers/Some.Analyzers.dll"], result.AnalyzerPaths);
        Assert.False(string.IsNullOrWhiteSpace(result.SdkVersion));
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task AuditBuild_StartsTheHostDotnet_NeverTheOneOfTheCopyAsync(string entryKind)
    {
        await ArrangeAsync("dotnet", entryKind, _hostPath);
        CorpusRepositoryEntry entry = new(Name: "copy", Projects: ["missing/App.csproj"]);
        TextWriter previous = Console.Error;
        await using StringWriter error = new();
        Console.SetError(error);
        (int exit, string stdout, string stderr) result;
        try
        {
            result = await AuditBuildRunner.RunBuildAsync(entry, Copy, _temp.Combine("audit.targets"), _temp.Combine("run"), usePolicy: false, Token);
        }
        finally
        {
            Console.SetError(previous);
        }

        Assert.False(File.Exists(Marker), "the audit build ran the dotnet of the copy");
        Assert.NotEqual(0, result.exit);
        Assert.Contains("MSB1009", result.stdout + result.stderr, StringComparison.Ordinal);
    }
}
