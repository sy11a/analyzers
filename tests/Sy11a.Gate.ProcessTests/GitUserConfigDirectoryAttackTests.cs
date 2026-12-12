using System.Diagnostics;
using Sy11a.Gate.Affected;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1446: the gate runs git on the host after sandboxed code of the checkout has run, and the sandboxes keep only
/// <c>$HOME</c> read-only, so a user config directory outside it is a word of the code under review. git reads its global
/// config, its default excludes file and its default attributes file from <c>$XDG_CONFIG_HOME/git/</c>, or from
/// <c>$HOME/.config/git/</c> when that is unset. None of them reaches the gate's git: a planted <c>ignore</c> hides no
/// untracked file from the change set, a planted <c>attributes</c> file neither hides the changed lines (<c>-diff</c>) nor
/// names a diff driver that runs, and a planted <c>config</c> runs no command (<c>diff.external</c>, a textconv). Each row
/// is shown hostile first by its control, the plain git of the fixtures. Real git, no network; Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitUserConfigDirectoryAttackTests : IDisposable
{
    private const string Untracked = "new.cs";

    // The home and, outside it, the config directory the sandboxed code could write.
    private readonly GitHomeScope _scope = new("sy11a-user-config-", configHomeName: "xdg");

    private readonly string _base;

    public GitUserConfigDirectoryAttackTests() => _base = _scope.Base;

    private string Home => _scope.Home;

    private string ConfigHome => _scope.ConfigHome;

    private string Marker => Path.Combine(_base, "command-ran");

    public static TheoryData<string> EntryNames => FilterDriverFixture.EntryNames;

    public static TheoryData<string> CommandKinds => ["diff-external", "textconv"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scope.Dispose();

    // The committed a.txt and b.txt, b.txt changed in the work tree, and an untracked new.cs.
    private async Task<string> CreateAsync()
    {
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_base, "repo", Token);
        await File.WriteAllTextAsync(Path.Combine(repository, "b.txt"), "b\nchanged\n", Token);
        await File.WriteAllTextAsync(Path.Combine(repository, Untracked), "class New;\n", Token);
        return repository;
    }

    // The repository of CreateAsync with the text given planted as git/<name> under the user config directory given.
    private async Task<string> CreateWithUserFileAsync(string userConfigDirectory, string name, string text)
    {
        string repository = await CreateAsync();
        RealGit.Write(userConfigDirectory, Path.Combine("git", name), text);
        return repository;
    }

    // The control of an ignore row: a plain git listing the untracked files of the repository does not list new.cs.
    private static async Task AssertAPlainGitHidesTheUntrackedFileAsync(string repository)
    {
        FixtureGitRun run = await HostileRepository.RunAsync(repository, _untrackedListing, Token);

        Assert.Equal(0, run.ExitCode);
        Assert.DoesNotContain(Untracked, run.Output, StringComparison.Ordinal);
    }

    // The plain git of a control, reading the global config as an unguarded git would: the fixture's /dev/null taken off.
    private static void ReadGlobalConfig(ProcessStartInfo startInfo) => _ = startInfo.Environment.Remove("GIT_CONFIG_GLOBAL");

    private static readonly string[] _untrackedListing = ["ls-files", "--others", "--exclude-standard"];

    // 1. An ignore under an XDG_CONFIG_HOME outside $HOME.
    [Fact]
    public async Task Control_APlainGitHidesTheUntrackedFileByTheIgnoreUnderXdgConfigHomeAsync()
    {
        string repository = await CreateWithUserFileAsync(ConfigHome, "ignore", "*.cs\n");

        await AssertAPlainGitHidesTheUntrackedFileAsync(repository);
    }

    [Theory]
    [MemberData(nameof(EntryNames))]
    public async Task AnIgnoreUnderAnXdgConfigHomeOutsideHomeHidesNoUntrackedFileAsync(string entry)
    {
        string repository = await CreateWithUserFileAsync(ConfigHome, "ignore", "*.cs\n");

        IReadOnlyCollection<string> changed = await FilterDriverFixture.ChangedAsync(repository, entry, _base, Token);

        Assert.Contains(Untracked, changed, StringComparer.Ordinal);
        Assert.Contains("b.txt", changed, StringComparer.Ordinal);
    }

    [Fact]
    public async Task AnIgnoreUnderAnXdgConfigHomeOutsideHomeHidesNoFileOfTheWorkingTreeListingAsync()
    {
        string repository = await CreateWithUserFileAsync(ConfigHome, "ignore", "*.cs\n");

        IReadOnlyList<string> files = await GitChanges.ListWorkingTreeFilesAsync(repository, Token);

        Assert.Contains(Untracked, files, StringComparer.Ordinal);
    }

    // 4. With XDG_CONFIG_HOME unset, git falls back to $HOME/.config/git/ignore: that default is emptied too.
    [Fact]
    public async Task Control_APlainGitHidesTheUntrackedFileByTheIgnoreUnderHomeDotConfigAsync()
    {
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", value: null);
        string repository = await CreateWithUserFileAsync(Path.Combine(Home, ".config"), "ignore", "*.cs\n");

        await AssertAPlainGitHidesTheUntrackedFileAsync(repository);
    }

    [Theory]
    [MemberData(nameof(EntryNames))]
    public async Task AnIgnoreUnderHomeDotConfigHidesNoUntrackedFileWhenXdgConfigHomeIsUnsetAsync(string entry)
    {
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", value: null);
        string repository = await CreateWithUserFileAsync(Path.Combine(Home, ".config"), "ignore", "*.cs\n");

        IReadOnlyCollection<string> changed = await FilterDriverFixture.ChangedAsync(repository, entry, _base, Token);

        Assert.Contains(Untracked, changed, StringComparer.Ordinal);
    }

    // 2. An attributes file under XDG_CONFIG_HOME: `-diff` would turn the changed lines into "Binary files differ", and a
    // diff driver it names would run the textconv of the repository's config.
    [Fact]
    public async Task Control_APlainDiffReadsTheBinaryAttributeUnderXdgConfigHomeAsync()
    {
        string repository = await CreateWithUserFileAsync(ConfigHome, "attributes", "*.txt -diff\n");

        await AssertAPlainDiffReadsTheBinaryAttributeAsync(repository);
    }

    [Fact]
    public async Task TheBinaryAttributeUnderXdgConfigHomeHidesNoChangedLineAsync()
    {
        string repository = await CreateWithUserFileAsync(ConfigHome, "attributes", "*.txt -diff\n");

        await AssertTheGatesChangedLinesKeepTheChangedLineAsync(repository);
    }

    // 5. With XDG_CONFIG_HOME unset, git falls back to $HOME/.config/git/attributes. No XDG_CONFIG_HOME is left for the gate
    // to remove, so the empty core.attributesFile of the shared settings alone keeps that default from the gate's git.
    [Fact]
    public async Task Control_APlainDiffReadsTheBinaryAttributeUnderHomeDotConfigAsync()
    {
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", value: null);
        string repository = await CreateWithUserFileAsync(Path.Combine(Home, ".config"), "attributes", "*.txt -diff\n");

        await AssertAPlainDiffReadsTheBinaryAttributeAsync(repository);
    }

    [Fact]
    public async Task TheBinaryAttributeUnderHomeDotConfigHidesNoChangedLineWhenXdgConfigHomeIsUnsetAsync()
    {
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", value: null);
        string repository = await CreateWithUserFileAsync(Path.Combine(Home, ".config"), "attributes", "*.txt -diff\n");

        await AssertTheGatesChangedLinesKeepTheChangedLineAsync(repository);
    }

    // The control of a binary-attribute row: a plain diff reads the planted -diff and shows b.txt as binary.
    private static async Task AssertAPlainDiffReadsTheBinaryAttributeAsync(string repository)
    {
        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["diff", "--no-textconv", "HEAD"], Token);

        Assert.Contains("Binary files", run.Output, StringComparison.Ordinal);
    }

    // The gate's changed lines still hold the changed line of b.txt: no planted -diff turned it into a binary file.
    private static async Task AssertTheGatesChangedLinesKeepTheChangedLineAsync(string repository)
    {
        ChangedLines lines = await GitChanges.GetChangedLinesAsync(repository, "HEAD", detectRenames: false, Token);

        Assert.True(lines.Touches("b.txt", 2, 2), "the changed line of b.txt is hidden");
    }

    // The driver is the repository's own (its config defines the textconv); only the attributes file under XDG_CONFIG_HOME
    // names it for the files.
    private async Task<string> CreateWithDriverNamedByTheUserAttributesAsync()
    {
        string repository = await CreateAsync();
        (string script, _) = await HostileRepository.MarkerScriptAsync(_base, "command", Token, exitCode: 0);
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "diff.evil.textconv", script);
        RealGit.Write(ConfigHome, Path.Combine("git", "attributes"), "*.txt diff=evil\n");
        return repository;
    }

    [Fact]
    public async Task Control_APlainDiffRunsTheDriverTheAttributesUnderXdgConfigHomeNameAsync()
    {
        string repository = await CreateWithDriverNamedByTheUserAttributesAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["diff", "HEAD"], Token);

        Assert.True(File.Exists(Marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task TheGatesDiffRunsNoDriverTheAttributesUnderXdgConfigHomeNameAsync()
    {
        string repository = await CreateWithDriverNamedByTheUserAttributesAsync();

        _ = await GitChanges.RunGitAsync(repository, ["diff", "HEAD"], hint: string.Empty, tempIndex: null, Token);

        Assert.False(File.Exists(Marker), "the gate's git ran a diff driver the user attributes file named");
    }

    // 3. A global config under XDG_CONFIG_HOME that runs a command on a diff: diff.external, or the textconv of a driver the
    // repository names in .git/info/attributes. The gate's git is run with a plain `diff`, the shape a caller without
    // --no-ext-diff or --no-textconv would pass: no global config is read at all.
    private async Task<string> CreateWithGlobalCommandAsync(string kind)
    {
        string repository = await CreateAsync();
        (string script, _) = await HostileRepository.MarkerScriptAsync(_base, "command", Token, exitCode: 0);
        if (kind is "diff-external")
        {
            RealGit.Write(ConfigHome, Path.Combine("git", "config"), "[diff]\n\texternal = " + script + "\n");
            return repository;
        }

        RealGit.Write(ConfigHome, Path.Combine("git", "config"), "[diff \"evil\"]\n\ttextconv = " + script + "\n");
        RealGit.Write(repository, Path.Combine(".git", "info", "attributes"), "*.txt diff=evil\n");
        return repository;
    }

    [Theory]
    [MemberData(nameof(CommandKinds))]
    public async Task Control_APlainGitThatReadsTheGlobalConfigRunsTheCommandAsync(string kind)
    {
        string repository = await CreateWithGlobalCommandAsync(kind);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["diff", "HEAD"], Token, configure: start => ReadGlobalConfig(start));

        Assert.True(File.Exists(Marker), "the fixture is not hostile: " + run.Describe());
    }

    [Theory]
    [MemberData(nameof(CommandKinds))]
    public async Task AGlobalConfigUnderXdgConfigHomeRunsNoCommandThroughTheGatesGitAsync(string kind)
    {
        string repository = await CreateWithGlobalCommandAsync(kind);

        _ = await GitChanges.RunGitAsync(repository, ["diff", "HEAD"], hint: string.Empty, tempIndex: null, Token);

        Assert.False(File.Exists(Marker), "the gate's git read the global config under XDG_CONFIG_HOME (" + kind + ")");
    }
}
