using System.Diagnostics;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// A program git looks up BY NAME on its PATH is never one committed in the checkout (#921). The mechanism row is a git
/// alias <c>!name</c>, which git runs through the shell by name; the real git, a temporary checkout, marker files and no
/// network. Every row sets the process PATH, so each puts it back. No production entry point of the gate reaches a
/// by-name key the tests could set: <c>credential.helper</c>, <c>gpg.program</c> and the like are emptied by the shared
/// <c>-c</c> list of #893, the transport is off, and a pager has no terminal; the alias row therefore proves the PATH
/// filtering itself.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitSafePathAttackTests : IDisposable
{
    private const string ToolName = "sy11a-planted-tool";

    // The alias `!tool "$@" ;` is a shell command line; "$@" and the semicolon keep git from running it directly.
    private const string ShellCommand = ToolName + " \"$@\" ;";

    // `git -c alias.x=!tool x`: the alias runs the planted tool by its bare name.
    private static readonly string[] _alias = ["-c", "alias.x=!" + ToolName, "x"];

    private readonly ProcessStateScope _state = new();

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-safepath-atk-").FullName);

    private readonly string _realPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    // The test process runs in a directory of its own: the checkout and the trusted entries are not below it.
    private void SetProcessDirectory()
        => Directory.SetCurrentDirectory(Directory.CreateDirectory(Path.Combine(_base, "cwd")).FullName);

    private static void PlantTool(string directory, string marker)
    {
        _ = Directory.CreateDirectory(directory);
        string tool = Path.Combine(directory, ToolName);
        File.WriteAllText(tool, "#!/bin/sh\n: > '" + marker + "'\n");
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the planted tool is a shell script");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void ApplyWhen(ProcessStartInfo start, bool apply)
    {
        if (!apply)
        {
            return;
        }

        GitEnvironment.Apply(start, start.WorkingDirectory);
    }

    private async Task<(string Checkout, string Marker)> CreateCheckoutWithToolInBinAsync()
    {
        (string checkout, _) = await HostileRepository.CreateCommittedAsync(_base, "checkout", Token);
        string marker = Path.Combine(_base, "bin-tool-ran");
        PlantTool(Path.Combine(checkout, "bin"), marker);
        SetProcessDirectory();
        return (checkout, marker);
    }

    [Fact]
    public async Task Control_WithTheCheckoutsBinFirstOnThePath_WithoutApply_TheCheckoutsToolRunsAsync()
    {
        (string checkout, string marker) = await CreateCheckoutWithToolInBinAsync();
        ProcessStateScope.SetPath(Path.Combine(checkout, "bin"), _realPath);

        FixtureGitRun run = await HostileRepository.RunAsync(checkout, _alias, Token, start => ApplyWhen(start, apply: false));

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task WithTheCheckoutsBinFirstOnThePath_ApplyRunsNotTheCheckoutsToolAsync()
    {
        (string checkout, string marker) = await CreateCheckoutWithToolInBinAsync();
        ProcessStateScope.SetPath(Path.Combine(checkout, "bin"), _realPath);

        FixtureGitRun run = await HostileRepository.RunAsync(checkout, _alias, Token, start => ApplyWhen(start, apply: true));

        Assert.False(File.Exists(marker), "the checkout's tool ran through the gate's PATH: " + run.Describe());
        Assert.True(run.ExitCode is not 0, "the alias found a tool: " + run.Describe());
    }

    [Fact]
    public async Task ATrustedToolOutsideTheCheckoutStillRunsThroughApplyAsync()
    {
        (string checkout, string checkoutMarker) = await CreateCheckoutWithToolInBinAsync();
        string trustedMarker = Path.Combine(_base, "trusted-tool-ran");
        PlantTool(Path.Combine(_base, "trusted"), trustedMarker);
        ProcessStateScope.SetPath(Path.Combine(checkout, "bin"), Path.Combine(_base, "trusted"), _realPath);

        FixtureGitRun run = await HostileRepository.RunAsync(checkout, _alias, Token, start => ApplyWhen(start, apply: true));

        Assert.True(File.Exists(trustedMarker), "the filtered PATH lost the outside entry: " + run.Describe());
        Assert.False(File.Exists(checkoutMarker), "the checkout's tool ran: " + run.Describe());
    }

    [Fact]
    public async Task Control_WithAnEmptyPathEntryAndTheToolInTheCheckout_WithoutApply_TheCheckoutsToolRunsAsync()
    {
        (string checkout, _) = await HostileRepository.CreateCommittedAsync(_base, "checkout", Token);
        string marker = Path.Combine(_base, "cwd-tool-ran");
        PlantTool(checkout, marker);
        SetProcessDirectory();
        ProcessStateScope.SetPath(string.Empty, _realPath);

        FixtureGitRun run = await HostileRepository.RunAsync(checkout, _alias, Token, start => ApplyWhen(start, apply: false));

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task WithAnEmptyPathEntryAndTheToolInTheCheckout_ApplyRunsNotTheCheckoutsToolAsync()
    {
        (string checkout, _) = await HostileRepository.CreateCommittedAsync(_base, "checkout", Token);
        string marker = Path.Combine(_base, "cwd-tool-ran");
        PlantTool(checkout, marker);
        SetProcessDirectory();
        ProcessStateScope.SetPath(string.Empty, _realPath);

        FixtureGitRun run = await HostileRepository.RunAsync(checkout, _alias, Token, start => ApplyWhen(start, apply: true));

        Assert.False(File.Exists(marker), "the checkout's tool ran through the empty entry: " + run.Describe());
    }

    [Fact]
    public async Task WithAnEmptyPathEntryAndTheCheckoutAsTheCurrentDirectory_ApplyRunsNotTheCheckoutsToolAsync()
    {
        (string checkout, _) = await HostileRepository.CreateCommittedAsync(_base, "checkout", Token);
        string marker = Path.Combine(_base, "cwd-tool-ran");
        PlantTool(checkout, marker);
        Directory.SetCurrentDirectory(checkout);
        ProcessStateScope.SetPath(string.Empty, _realPath);

        FixtureGitRun run = await HostileRepository.RunAsync(checkout, _alias, Token, start => ApplyWhen(start, apply: true));

        Assert.False(File.Exists(marker), "the checkout's tool ran through the empty entry: " + run.Describe());
    }

    // #921 M1: the entry <outside>/link/../bin is <outside>/bin lexically and passes the checks, but the kernel resolves
    // the ".." after the link to <checkout>/sub, so a lookup by name finds <checkout>/bin/<name>.
    private async Task<(string Checkout, string Marker, string Entry)> CreateDotDotThroughLinkAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        (string checkout, string marker) = await CreateCheckoutWithToolInBinAsync();
        string outside = Path.Combine(_base, "outside");
        _ = Directory.CreateDirectory(Path.Combine(outside, "bin"));
        _ = Directory.CreateDirectory(Path.Combine(checkout, "sub"));
        _ = Directory.CreateSymbolicLink(Path.Combine(outside, "link"), Path.Combine(checkout, "sub"));
        return (checkout, marker, Path.Combine(outside, "link", "..", "bin"));
    }

    [Fact]
    public async Task Control_AnEntryWhoseDotDotLeadsThroughALinkIntoTheCheckout_WithoutApply_TheCheckoutsToolRunsAsync()
    {
        (string checkout, string marker, string entry) = await CreateDotDotThroughLinkAsync();
        ProcessStateScope.SetPath(entry, _realPath);

        FixtureGitRun run = await HostileRepository.RunAsync(checkout, _alias, Token, start => ApplyWhen(start, apply: false));

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task AnEntryWhoseDotDotLeadsThroughALinkIntoTheCheckout_ApplyRunsNotTheCheckoutsToolAsync()
    {
        (string checkout, string marker, string entry) = await CreateDotDotThroughLinkAsync();
        ProcessStateScope.SetPath(entry, _realPath);

        FixtureGitRun run = await HostileRepository.RunAsync(checkout, _alias, Token, start => ApplyWhen(start, apply: true));

        Assert.False(File.Exists(marker), "the checkout's tool ran through the link and the dot-dot: " + run.Describe());
    }

    // #921 M2: the entry <outside>/l2 leads to the directory "<base>/a:<checkout>/bin"; kept whole in a PATH, it splits into
    // <base>/a and <checkout>/bin.
    private async Task<(string Checkout, string Marker, string Entry)> CreateSeparatorLinkAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlinks and a separator in a file name need Unix");
        (string checkout, string marker) = await CreateCheckoutWithToolInBinAsync();
        string target = Path.Combine(_base, "a" + Path.PathSeparator + Path.Combine(checkout, "bin"));
        _ = Directory.CreateDirectory(target);
        string outside = Path.Combine(_base, "outside");
        _ = Directory.CreateDirectory(outside);
        string link = Path.Combine(outside, "l2");
        _ = Directory.CreateSymbolicLink(link, target);
        return (checkout, marker, link);
    }

    [Fact]
    public async Task Control_ALinkWhoseTargetNameHoldsThePathSeparator_WithoutApply_TheCheckoutsToolRunsAsync()
    {
        (string checkout, string marker, string entry) = await CreateSeparatorLinkAsync();
        ProcessStateScope.SetPath(RealPath.Of(entry), _realPath);

        FixtureGitRun run = await HostileRepository.RunAsync(checkout, _alias, Token, start => ApplyWhen(start, apply: false));

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task ALinkWhoseTargetNameHoldsThePathSeparator_ApplyRunsNotTheCheckoutsToolAsync()
    {
        (string checkout, string marker, string entry) = await CreateSeparatorLinkAsync();
        ProcessStateScope.SetPath(entry, _realPath);

        FixtureGitRun run = await HostileRepository.RunAsync(checkout, _alias, Token, start => ApplyWhen(start, apply: true));

        Assert.False(File.Exists(marker), "the checkout's tool ran through the split link target: " + run.Describe());
    }

    // Every PATH entry is dropped and the current directory is a checkout holding the tool. An empty PATH makes execvp
    // search the current directory; an Apply'd start info has no PATH at all. No git is on that PATH, so the run starts the
    // git that was resolved before the PATH was set.
    private async Task<(string Checkout, string Marker, string Git)> CreateCheckoutWithToolAsCurrentDirectoryAsync()
    {
        (string checkout, _) = await HostileRepository.CreateCommittedAsync(_base, "checkout", Token);
        string git = GitExecutable.Resolve() ?? throw new InvalidOperationException("git is not on the PATH");
        string marker = Path.Combine(_base, "cwd-tool-ran");
        PlantTool(checkout, marker);
        Directory.SetCurrentDirectory(checkout);
        ProcessStateScope.SetPath(string.Empty, ".", Path.Combine(checkout, "bin"));
        return (checkout, marker, git);
    }

    private static async Task<FixtureGitRun> AliasWithGitAsync(string git, string checkout, Action<ProcessStartInfo> configure, string? command = null)
    {
        ProcessStartInfo startInfo = new(git)
        {
            WorkingDirectory = checkout,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("alias.x=!" + (command ?? ToolName));
        startInfo.ArgumentList.Add("x");
        foreach (string key in startInfo.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.Ordinal)).ToList())
        {
            _ = startInfo.Environment.Remove(key);
        }

        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        configure(startInfo);
        using Process process = new() { StartInfo = startInfo };
        _ = process.Start();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(Token);
        Task<string> stderr = process.StandardError.ReadToEndAsync(Token);
        await process.WaitForExitAsync(Token);
        return new FixtureGitRun(process.ExitCode, await stdout, await stderr);
    }

    [Fact]
    public async Task Control_AnEmptyPathAndTheToolInTheCurrentDirectory_TheCheckoutsToolRunsAsync()
    {
        (string checkout, string marker, string git) = await CreateCheckoutWithToolAsCurrentDirectoryAsync();

        FixtureGitRun run = await AliasWithGitAsync(git, checkout, start => start.Environment["PATH"] = string.Empty);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task WhenEveryPathEntryIsDropped_ApplyRunsNotTheToolOfTheCurrentDirectoryAsync()
    {
        (string checkout, string marker, string git) = await CreateCheckoutWithToolAsCurrentDirectoryAsync();

        FixtureGitRun run = await AliasWithGitAsync(git, checkout, start => GitEnvironment.Apply(start, start.WorkingDirectory));

        Assert.False(File.Exists(marker), "the checkout's tool ran through an empty PATH: " + run.Describe());
        Assert.True(run.ExitCode is not 0, "the alias found a tool: " + run.Describe());
    }

    // The last resort: the root "/" drops every PATH entry and the fallback too, so Apply sets PATH=/dev/null. A by-name
    // lookup of the child (git runs a `!` alias through the shell, or directly) searches a non-directory and finds nothing,
    // the tool in the current directory included.
    [Fact]
    public async Task WithThePathADevNullSentinel_ApplyRunsNotTheToolOfTheCurrentDirectoryAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no /dev/null");
        (string checkout, string marker, string git) = await CreateCheckoutWithToolAsCurrentDirectoryAsync();
        string path = string.Empty;

        FixtureGitRun run = await AliasWithGitAsync(
            git,
            checkout,
            start =>
            {
                GitEnvironment.Apply(start, "/");
                path = start.Environment["PATH"] ?? string.Empty;
            });

        Assert.Equal("/dev/null", path, StringComparer.Ordinal);
        Assert.False(File.Exists(marker), "the checkout's tool ran with PATH=/dev/null: " + run.Describe());
        Assert.True(run.ExitCode is not 0, "the alias found a tool: " + run.Describe());
    }

    [Fact]
    public async Task WithThePathADevNullSentinel_AShellCommandAliasFindsNothingAndRunsNothingAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no /dev/null");
        (string checkout, string marker, string git) = await CreateCheckoutWithToolAsCurrentDirectoryAsync();

        // A shell metacharacter makes git run the alias through sh -c instead of directly.
        FixtureGitRun run = await AliasWithGitAsync(git, checkout, start => GitEnvironment.Apply(start, "/"), ShellCommand);

        Assert.False(File.Exists(marker), "the checkout's tool ran through sh -c: " + run.Describe());
        Assert.True(run.ExitCode is not 0, "the alias found a tool: " + run.Describe());
    }

    [Fact]
    public async Task Control_AShellCommandAliasWithAnEmptyPathRunsTheToolOfTheCurrentDirectoryAsync()
    {
        (string checkout, string marker, string git) = await CreateCheckoutWithToolAsCurrentDirectoryAsync();

        FixtureGitRun run = await AliasWithGitAsync(git, checkout, start => start.Environment["PATH"] = string.Empty, ShellCommand);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }
}
