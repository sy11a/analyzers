using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The typed options of the bounded git runner (N13 slice C): the environment words of a caller are the allowlist's and a
/// foreign name is refused by name before a git starts, the options hold no hook over the start (no program, no PATH), the
/// `-c` settings, the pin and the transport land where the runner puts them, every failure carries its typed kind
/// (<see cref="GitReadBreachKind"/>), the stderr of a run reaches a report escaped (<see cref="BoundedGit.GitRun.SanitisedError"/>),
/// and the typed stdin writer runs beside the pumps - a writer that fails or never ends is a typed failure, never a hang.
/// Driven with a fake <c>git</c> script planted as the only entry of the <c>PATH</c>. Unix only: the fake git is a shell
/// script.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class BoundedGitTypedOptionsTests : IDisposable
{
    private readonly ProcessStateScope _state = new(
        "GIT_DIR", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_OPTIONAL_LOCKS");

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-typedopts-").FullName);

    private readonly string _root;

    private readonly string _bin;

    private readonly string _record;

    public BoundedGitTypedOptionsTests()
    {
        // Outside every fixture: the resolver skips PATH entries below the current directory.
        string outside = Path.Combine(_base, "outside");
        _ = Directory.CreateDirectory(outside);
        Directory.SetCurrentDirectory(outside);
        _root = PlantedGit.CreateRepository(_base);
        _bin = Path.Combine(_base, "bin");
        _record = Path.Combine(_base, "record");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A bound on a run that must not hang: far above every deadline of these rows, far below the test's own patience.
    private static readonly TimeSpan _noHang = TimeSpan.FromSeconds(30);

    // The arguments of every run here: one plain command, the rows vary the options around it.
    private static readonly string[] _status = ["status"];

    // The cap of the escaped stderr (GitStderrSanitiser): 4 KiB of characters.
    private const int EscapedCap = 4 * 1024;

    // The note the runner puts behind the escaped stderr when it kept only the first 64 KiB of it.
    private const string TruncationNote = "\n[stderr truncated at 65536 bytes]";

    public void Dispose()
    {
        RootOwnedSeam.Reset();
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    // The fake git is the only entry of the PATH; the script itself finds the tools it uses. The seam answers the
    // user-owned script as root-owned, so the rows pin how the runner judges it and nothing else.
    private void PlantGit(string body)
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the fake git is a shell script");
        _ = PlantedGit.Plant(_bin, "#!/bin/sh\nPATH=/usr/bin:/bin:/usr/sbin\nexport PATH\n" + body + "\n");
        ProcessStateScope.SetPath(_bin);
        RootOwnedSeam.Set();
    }

    // A fake git that records its environment and then its arguments, one per line, and exits 0.
    private void PlantRecordingGit()
        => PlantGit($"env > '{_record}'\nprintf 'ARG=%s\\n' \"$@\" >> '{_record}'");

    private async Task<List<string>> RecordedArgumentsAsync()
    {
        string[] lines = await File.ReadAllLinesAsync(_record, Token);
        return [.. lines.Where(line => line.StartsWith("ARG=", StringComparison.Ordinal)).Select(line => line["ARG=".Length..])];
    }

    // The run on the thread pool, bounded by _noHang: a run that hangs fails the row instead of holding the test.
    // Plants the recording git, runs a status with the one caller setting given, asserts git ran and exited 0, and returns
    // the arguments it was started with.
    private async Task<List<string>> RunAcceptedAsync(string key, string value)
    {
        PlantRecordingGit();
        BoundedGit.GitRunOptions options = new(1000, Deadline: null) { ExtraConfig = [new(key, value)] };
        BoundedGit.GitRun run = await BoundedGit.RunAsync(_root, _status, options, Token);
        Assert.Equal(0, run.ExitCode);
        return await RecordedArgumentsAsync();
    }

    // Plants the recording git, runs a status with the options given, asserts the run is refused before git starts (no
    // record), and returns the refusal.
    private async Task<ArgumentException> RunRefusedAsync(BoundedGit.GitRunOptions options)
    {
        PlantRecordingGit();
        ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(async () => await BoundedGit.RunAsync(_root, _status, options, Token));
        Assert.False(File.Exists(_record), "git started although the options were refused");
        return ex;
    }

    private async Task<GitReadException> FailureWithinAsync(BoundedGit.GitRunOptions options)
    {
        Task<BoundedGit.GitRun> run = Task.Run(async () => await BoundedGit.RunAsync(_root, _status, options, Token), Token);
        GitReadException? failure = null;
        try
        {
            // A run that hangs ends here in a TimeoutException; a run that answers leaves the failure null.
            _ = await run.WaitAsync(_noHang, TimeProvider.System, Token);
        }
        catch (GitReadException ex)
        {
            failure = ex;
        }

        Assert.NotNull(failure);
        return failure;
    }

    // ---- the environment words are the allowlist's

    [Theory]
    [InlineData("PATH")]
    [InlineData("GIT_DIR")]
    [InlineData("GIT_EXEC_PATH")]
    [InlineData("LD_PRELOAD")]
    [InlineData("GIT_ALLOW_PROTOCOL")]
    [InlineData("GIT_NO_LAZY_FETCH")]
    [InlineData("GIT_CONFIG_GLOBAL")]
    [InlineData("git_index_file")]
    [InlineData("")]
    public async Task RunAsync_AForeignEnvironmentName_IsRefusedByNameBeforeGitStartsAsync(string name)
    {
        BoundedGit.GitRunOptions options = new(1000, Deadline: null)
        {
            ExtraEnvironment = [new("GIT_INDEX_FILE", "/explicit/index"), new(name, "/planted")],
        };

        ArgumentException ex = await RunRefusedAsync(options);

        Assert.Contains("'" + name + "'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("allowlist", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_EveryAllowedEnvironmentWord_ReachesGitOverAnInheritedOneAsync()
    {
        PlantRecordingGit();
        Environment.SetEnvironmentVariable("GIT_OBJECT_DIRECTORY", "/inherited/objects");
        BoundedGit.GitRunOptions options = new(1000, Deadline: null)
        {
            ExtraEnvironment =
            [
                new("GIT_INDEX_FILE", "/explicit/index"),
                new("GIT_OBJECT_DIRECTORY", "/explicit/objects"),
                new("GIT_ALTERNATE_OBJECT_DIRECTORIES", "/explicit/alternates"),
                new("GIT_CONFIG_NOSYSTEM", "1"),
                new("GIT_OPTIONAL_LOCKS", "0"),
            ],
        };

        BoundedGit.GitRun run = await BoundedGit.RunAsync(_root, _status, options, Token);

        Assert.Equal(0, run.ExitCode);
        string[] lines = await File.ReadAllLinesAsync(_record, Token);
        Assert.Contains("GIT_INDEX_FILE=/explicit/index", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_OBJECT_DIRECTORY=/explicit/objects", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_ALTERNATE_OBJECT_DIRECTORIES=/explicit/alternates", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_CONFIG_NOSYSTEM=1", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_OPTIONAL_LOCKS=0", lines, StringComparer.Ordinal);
        Assert.DoesNotContain("GIT_OBJECT_DIRECTORY=/inherited/objects", lines, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("GIT_INDEX_FILE", true)]
    [InlineData("GIT_OBJECT_DIRECTORY", true)]
    [InlineData("GIT_ALTERNATE_OBJECT_DIRECTORIES", true)]
    [InlineData("GIT_CONFIG_NOSYSTEM", true)]
    [InlineData("GIT_OPTIONAL_LOCKS", true)]
    [InlineData("GIT_DIR", false)]
    [InlineData("PATH", false)]
    [InlineData("Git_Index_File", false)]
    public void TheAllowlist_NamesTheGatesOwnWordsAlone(string name, bool allowed)
        => Assert.Equal(allowed, GitEnvAllowlist.IsAllowed(name));

    [Fact]
    public void TheAllowlist_RefusesAForeignNameByName()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => GitEnvAllowlist.EnsureAllowed("LD_PRELOAD"));

        Assert.Contains("'LD_PRELOAD'", ex.Message, StringComparison.Ordinal);
    }

    // #1446: GIT_CONFIG_NOSYSTEM is on the list with its value fixed to the shared environment's 1. The runner sets a
    // caller's words last, so a 0 would turn the system config back on: any other value is refused, by name and value.
    [Theory]
    [InlineData("0")]
    [InlineData("")]
    [InlineData("true")]
    public void TheAllowlist_RefusesTheSystemConfigWordWithAnotherValueThanOne(string value)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => GitEnvAllowlist.EnsureAllowed("GIT_CONFIG_NOSYSTEM", value));

        Assert.Contains("'GIT_CONFIG_NOSYSTEM'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("'" + value + "'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAllowlist_TakesTheSystemConfigWordWithOne()
        => Assert.Null(Record.Exception(() => GitEnvAllowlist.EnsureAllowed("GIT_CONFIG_NOSYSTEM", "1")));

    [Fact]
    public async Task RunAsync_TheSystemConfigWordWithZero_IsRefusedBeforeGitStartsAsync()
    {
        BoundedGit.GitRunOptions options = new(1000, Deadline: null) { ExtraEnvironment = [new("GIT_CONFIG_NOSYSTEM", "0")] };

        ArgumentException ex = await RunRefusedAsync(options);

        Assert.Contains("'GIT_CONFIG_NOSYSTEM'", ex.Message, StringComparison.Ordinal);
    }

    // ---- the options hold no hook over the start

    [Fact]
    public void TheOptions_HoldNoHookThatCouldReplaceTheProgramOrThePath()
    {
        Type[] typed =
        [
            typeof(long),
            typeof(TimeSpan?),
            typeof(GitTransport),
            typeof(IReadOnlyList<KeyValuePair<string, string>>),
            typeof(string),
            typeof(GitStandardInputWriter),
        ];
        PropertyInfo[] properties = typeof(BoundedGit.GitRunOptions).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        Assert.NotEmpty(properties);
        Assert.All(
            properties.Where(property => property.Name is not "EqualityContract"),
            property => Assert.Contains(property.PropertyType, typed));
        Assert.DoesNotContain(properties, property => property.Name is "Configure");
        ParameterInfo[] writer = typeof(GitStandardInputWriter).GetMethod("Invoke")!.GetParameters();
        Type[] expected = [typeof(Stream), typeof(CancellationToken)];
        Assert.Equal(expected, writer.Select(parameter => parameter.ParameterType));
        Assert.DoesNotContain(
            typeof(BoundedGit.GitRunOptions).GetConstructors().SelectMany(constructor => constructor.GetParameters()),
            parameter => parameter.ParameterType == typeof(ProcessStartInfo));
    }

    // ---- the pin, the settings and the transport land where the runner puts them

    [Fact]
    public async Task RunAsync_ThePin_IsTheGitDirOverAnInheritedOneAsync()
    {
        PlantRecordingGit();
        Environment.SetEnvironmentVariable("GIT_DIR", "/inherited/git-dir");
        BoundedGit.GitRunOptions options = new(1000, Deadline: null) { PinRepositoryPath = "/pinned/repository.git" };

        _ = await BoundedGit.RunAsync(_root, _status, options, Token);

        string[] lines = await File.ReadAllLinesAsync(_record, Token);
        Assert.Contains("GIT_DIR=/pinned/repository.git", lines, StringComparer.Ordinal);
        Assert.DoesNotContain("GIT_DIR=/inherited/git-dir", lines, StringComparer.Ordinal);
    }

    [Fact]
    public async Task RunAsync_NoPin_LeavesNoGitDirAtAllAsync()
    {
        PlantRecordingGit();
        Environment.SetEnvironmentVariable("GIT_DIR", "/inherited/git-dir");

        _ = await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, Deadline: null), Token);

        Assert.DoesNotContain(await File.ReadAllLinesAsync(_record, Token), line => line.StartsWith("GIT_DIR=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_TheCallersSettings_GoBehindTheSharedListAndAheadOfTheReadPairsAndTheSubcommandAsync()
    {
        PlantRecordingGit();
        BoundedGit.GitRunOptions options = new(1000, Deadline: null)
        {
            ExtraConfig = [new("core.hooksPath", "/caller/hooks"), new("protocol.version", "2"), new("core.fsmonitor", "false")],
        };

        _ = await BoundedGit.RunAsync(_root, _status, options, Token);

        List<string> arguments = await RecordedArgumentsAsync();
        int shared = arguments.IndexOf("protocol.allow=never");
        int hooks = arguments.IndexOf("core.hooksPath=/caller/hooks");
        int version = arguments.IndexOf("protocol.version=2");
        int readPair = arguments.IndexOf("core.untrackedCache=false");
        int subcommand = arguments.IndexOf("status");
        Assert.True(shared >= 0 && shared < hooks, string.Join(' ', arguments));
        Assert.True(hooks < version && version < readPair && readPair < subcommand, string.Join(' ', arguments));
        Assert.Equal("-c", arguments[hooks - 1]);
        Assert.Equal("-c", arguments[version - 1]);
        _ = Assert.Single(arguments, argument => argument is "core.fsmonitor=false");
        Assert.Equal(arguments.Count - 1, subcommand);
    }

    [Theory]
    [InlineData("")]
    [InlineData("core.hooksPath=/x")]
    public async Task RunAsync_ASettingKeyThatIsNoKey_IsRefusedBeforeGitStartsAsync(string key)
    {
        BoundedGit.GitRunOptions options = new(1000, Deadline: null) { ExtraConfig = [new(key, "value")] };

        ArgumentException ex = await RunRefusedAsync(options);

        Assert.Contains("is not a config key", ex.Message, StringComparison.Ordinal);
    }

    // ---- the `-c` keys of a caller are an allowlist (m3)

    [Theory]
    [InlineData("include.path")]
    [InlineData("includeIf.gitdir:/x.path")]
    [InlineData("credential.https://example.com.helper")]
    [InlineData("safe.directory")]
    [InlineData("filter.x.clean")]
    [InlineData("diff.external")]
    [InlineData("url.https://a/.insteadOf")]
    [InlineData("http.sslVerify")]
    [InlineData("http.proxy")]
    [InlineData("alias.x")]
    [InlineData("core.sshCommand")]
    [InlineData("Include.Path")]
    public async Task RunAsync_AKeyTheGatesCallersNeverPass_IsRefusedByNameBeforeGitStartsAsync(string key)
    {
        BoundedGit.GitRunOptions options = new(1000, Deadline: null) { ExtraConfig = [new(key, "/planted")] };

        ArgumentException ex = await RunRefusedAsync(options);

        Assert.Contains("'" + key + "'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("is not a key the gate's callers pass", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("core.hooksPath", "/caller/hooks")]
    [InlineData("core.splitIndex", "false")]
    [InlineData("core.untrackedCache", "keep")]
    [InlineData("index.sparse", "false")]
    [InlineData("protocol.version", "2")]
    [InlineData("transfer.bundleURI", "false")]
    [InlineData("transfer.fsckObjects", "true")]
    [InlineData("CORE.HOOKSPATH", "/caller/hooks")]
    [InlineData("Protocol.Version", "2")]
    [InlineData("transfer.FSCKOBJECTS", "true")]
    public async Task RunAsync_AnAllowedKeyInAnyCase_IsAcceptedAndGoesBehindTheSharedListAsync(string key, string value)
    {
        List<string> arguments = await RunAcceptedAsync(key, value);

        int caller = arguments.IndexOf(key + "=" + value);
        Assert.True(caller > LastSharedIndex(arguments), string.Join(' ', arguments));
        Assert.True(caller < arguments.IndexOf("status"), string.Join(' ', arguments));
        Assert.Equal("-c", arguments[caller - 1]);
    }

    [Theory]
    [InlineData("gc.auto", "0")]
    [InlineData("credential.helper", "")]
    [InlineData("core.fsmonitor", "false")]
    [InlineData("core.alternateRefsCommand", "exit 0 #")]
    [InlineData("core.excludesFile", "")]
    [InlineData("core.attributesFile", "")]
    public async Task RunAsync_AnExactRepeatOfASharedPair_IsAcceptedAndRidesOnceAsync(string key, string value)
    {
        List<string> arguments = await RunAcceptedAsync(key, value);

        _ = Assert.Single(arguments, argument => argument == key + "=" + value);
    }

    [Theory]
    [InlineData("gc.auto", "1")]
    [InlineData("credential.helper", "store")]
    [InlineData("core.fsmonitor", "true")]
    [InlineData("Core.FsMonitor", "/planted/monitor")]
    [InlineData("core.alternateRefsCommand", "/planted/refs")]
    [InlineData("core.excludesFile", "/x")]
    [InlineData("core.attributesFile", "/x")]
    [InlineData("Core.ExcludesFile", "/x")]
    public async Task RunAsync_ASharedKeyWithAnotherValue_IsRefusedByNameBeforeGitStartsAsync(string key, string value)
    {
        BoundedGit.GitRunOptions options = new(1000, Deadline: null) { ExtraConfig = [new(key, value)] };

        ArgumentException ex = await RunRefusedAsync(options);

        // Refused as a pair of the shared list (#1446 adds core.excludesFile and core.attributesFile to it), not merely as a
        // key no caller passes.
        Assert.Contains("'" + key + "' is a setting of the shared list", ex.Message, StringComparison.Ordinal);
    }

    // The index of the last pair of the shared list in the recorded arguments: the fixed pairs, the hooks path (the git
    // itself) and the protocol deny of the local transport.
    private int LastSharedIndex(List<string> arguments)
    {
        int hooks = arguments.FindIndex(argument => argument.StartsWith("core.hooksPath=" + _bin, StringComparison.Ordinal));
        Assert.True(hooks >= 0, string.Join(' ', arguments));
        return GitEnvironment.SharedSettingPairs
            .Select(pair => arguments.IndexOf(pair.Key + "=" + pair.Value))
            .Append(arguments.IndexOf("protocol.allow=never"))
            .Append(hooks)
            .Max();
    }

    [Fact]
    public async Task RunAsync_TheLocalTransport_RefusesEveryProtocolAsync()
    {
        PlantRecordingGit();

        _ = await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, Deadline: null), Token);

        Assert.Contains("GIT_ALLOW_PROTOCOL=", await File.ReadAllLinesAsync(_record, Token), StringComparer.Ordinal);
        Assert.Contains("protocol.allow=never", await RecordedArgumentsAsync(), StringComparer.Ordinal);
    }

    [Fact]
    public async Task RunAsync_TheFetchTransport_AllowsHttpsAloneWithoutTheProtocolDenyAsync()
    {
        PlantRecordingGit();
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(30)) { Transport = GitTransport.FetchAllowed };

        _ = await BoundedGit.RunAsync(_root, _status, options, Token);

        Assert.Contains("GIT_ALLOW_PROTOCOL=https", await File.ReadAllLinesAsync(_record, Token), StringComparer.Ordinal);
        Assert.DoesNotContain("protocol.allow=never", await RecordedArgumentsAsync(), StringComparer.Ordinal);
    }

    // ---- every failure carries its typed kind

    [Fact]
    public async Task RunAsync_APastTheDeadline_IsTheTimeoutKindAsync()
    {
        PlantGit("exec sleep 30");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, TimeSpan.FromSeconds(1)), Token));

        Assert.Equal(GitReadBreachKind.Timeout, ex.Kind);
    }

    [Fact]
    public async Task RunAsync_AnOutputThatDoesNotCloseAfterTheExit_IsTheTimeoutKindAsync()
    {
        PlantGit("sleep 30 &\nexit 0");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, TimeSpan.FromSeconds(1)), Token));

        Assert.Equal(GitReadBreachKind.Timeout, ex.Kind);
    }

    [Fact]
    public async Task RunAsync_AnOutputOverTheCap_IsTheOutputCapKindAsync()
    {
        PlantGit("head -c 5000 /dev/zero");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, Deadline: null), Token));

        Assert.Equal(GitReadBreachKind.OutputCap, ex.Kind);
    }

    [Fact]
    public async Task RunAsync_AStandardErrorOverTheCeiling_IsTheErrorCapKindAsync()
    {
        PlantGit("head -c 70000000 /dev/zero >&2");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, Deadline: null), Token));

        Assert.Equal(GitReadBreachKind.ErrorCap, ex.Kind);
    }

    [Fact]
    public async Task RunBytesAsync_ANonZeroExit_IsTheExitCodeKindAsync()
    {
        PlantGit("echo err >&2\nexit 3");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunBytesAsync(_root, ["status"], 1000, deadline: null, Token));

        Assert.Equal(GitReadBreachKind.ExitCode, ex.Kind);
    }

    [Fact]
    public async Task RunTextAsync_AnOutputThatIsNoUtf8_IsTheReadFailureKindAsync()
    {
        PlantGit("printf 'a\\377b'");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunTextAsync(_root, ["status"], 1000, deadline: null, Token));

        Assert.Equal(GitReadBreachKind.ReadFailure, ex.Kind);
    }

    [Fact]
    public async Task RunAsync_NoGitOnThePath_IsTheStartFailureKindAsync()
    {
        ProcessStateScope.SetPath(PlantedGit.CreateEmptyBin(_base));

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, Deadline: null), Token));

        Assert.Equal(GitReadBreachKind.StartFailure, ex.Kind);
    }

    [Fact]
    public async Task RunAsync_AGitThatCannotStart_IsTheStartFailureKindAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the unix file mode decides");
        _ = await PlantedGit.PlantAsync(_bin, "not a program\n", Token);
        ProcessStateScope.SetPath(_bin);
        RootOwnedSeam.Set();

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, Deadline: null), Token));

        Assert.Equal(GitReadBreachKind.StartFailure, ex.Kind);
    }

    [Fact]
    public void AFailureThatIsNoBreachOfTheRunner_CarriesTheNoneKind()
    {
        GitReadException plain = new("an answer in no known form");
        GitReadException wrapped = new("an answer in no known form", new IOException("inner"));
        GitReadException typed = new(GitReadBreachKind.Timeout, "timed out", innerException: null);

        Assert.Equal(GitReadBreachKind.None, plain.Kind);
        Assert.Equal(GitReadBreachKind.None, wrapped.Kind);
        Assert.Equal(GitReadBreachKind.None, new GitReadException().Kind);
        Assert.Equal(GitReadBreachKind.Timeout, typed.Kind);
        Assert.Null(typed.InnerException);
    }

    // ---- the stderr of a run, as a report carries it

    [Fact]
    public async Task RunAsync_TheSanitisedError_EscapesEveryCharacterThatCouldForgeAsync()
    {
        PlantGit("printf 'bad\\001tick`slash\\\\lit\\\\u000A\\nforged: line\\n' >&2\nexit 2");

        BoundedGit.GitRun run = await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, Deadline: null), Token);

        Assert.Equal(2, run.ExitCode);
        Assert.Equal(@"bad\u0001tick\u0060slash\\lit\\u000A\u000Aforged: line", run.SanitisedError);
    }

    [Fact]
    public async Task RunAsync_NoStandardError_IsTheEmptySanitisedErrorAsync()
    {
        PlantGit("exit 0");

        BoundedGit.GitRun run = await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, Deadline: null), Token);

        Assert.Equal(string.Empty, run.SanitisedError);
    }

    [Fact]
    public async Task RunAsync_ATruncatedStandardError_EndsTheSanitisedErrorWithTheNoteAsync()
    {
        PlantGit("printf 'x`' >&2\nhead -c 200000 /dev/zero | tr '\\0' w >&2\nexit 1");

        BoundedGit.GitRun run = await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, Deadline: null), Token);

        // The escaped text is capped at 4 KiB of characters (m4), not the 64 KiB of bytes the runner kept: x, the escaped
        // backtick and 4089 w fill the cap exactly, and the note of the runner follows.
        Assert.True(run.ErrorTruncated);
        Assert.Equal(TruncationNote, run.TruncationNote);
        Assert.StartsWith(@"x\u0060www", run.SanitisedError, StringComparison.Ordinal);
        Assert.EndsWith("w" + TruncationNote, run.SanitisedError, StringComparison.Ordinal);
        Assert.Equal(EscapedCap + TruncationNote.Length, run.SanitisedError.Length);
    }

    [Fact]
    public async Task RunAsync_ATruncatedStandardErrorOfBackticks_IsCutAtTheEndOfAnEscapeThenTheNoteAsync()
    {
        // 70000 backticks: past the 64 KiB the runner keeps, and each one six characters escaped - 682 whole escapes fit
        // the cap (4092 characters), a 683rd would end inside it.
        PlantGit("head -c 70000 /dev/zero | tr '\\0' '`' >&2\nexit 1");

        BoundedGit.GitRun run = await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, Deadline: null), Token);

        Assert.True(run.ErrorTruncated);
        Assert.Equal(string.Concat(Enumerable.Repeat(@"\u0060", EscapedCap / 6)) + TruncationNote, run.SanitisedError);
    }

    [Fact]
    public async Task RunAsync_TheOutputMemory_IsTheRunnersOwnBytesNotACopyAsync()
    {
        PlantGit("printf 'answer'");

        BoundedGit.GitRun run = await BoundedGit.RunAsync(_root, _status, new BoundedGit.GitRunOptions(1000, Deadline: null), Token);

        Assert.Equal("answer", Encoding.UTF8.GetString(run.OutputMemory.Span));
        Assert.True(
            Unsafe.AreSame(ref MemoryMarshal.GetReference(run.OutputMemory.Span), ref MemoryMarshal.GetReference(run.OutputBytes())),
            "the memory of the answer and its bytes are two copies");
    }

    // ---- the typed stdin writer

    [Fact]
    public async Task RunAsync_TheWritersWords_ReachGitAndItsAnswerComesBackAsync()
    {
        PlantGit("cat");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(10))
        {
            StandardInputWriter = async (stdin, ct) => await stdin.WriteAsync("one\ntwo\n"u8.ToArray(), ct),
        };

        BoundedGit.GitRun run = await BoundedGit.RunAsync(_root, _status, options, Token);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("one\ntwo\n", Encoding.UTF8.GetString(run.OutputMemory.Span));
    }

    [Fact]
    public async Task RunAsync_AWriterThatFailsWhileGitWaits_IsATypedFailureLongBeforeTheDeadlineAsync()
    {
        // Git waits for its input; the failed write closes the pipe, git sees the end of it and exits without explaining
        // the failure (#1246 item 2: a child that never exits keeps the run until the deadline, so this one exits).
        PlantGit("cat > /dev/null\nexit 0");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(25))
        {
            StandardInputWriter = async (_, _) =>
            {
                await Task.Yield();
                throw new IOException("the writer broke");
            },
        };
        Stopwatch clock = Stopwatch.StartNew();

        GitReadException ex = await FailureWithinAsync(options);

        Assert.Equal(GitReadBreachKind.ReadFailure, ex.Kind);
        Assert.Contains("could not write git's standard input: the writer broke", ex.Message, StringComparison.Ordinal);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), "the failed write waited for the deadline");
    }

    [Fact]
    public async Task RunAsync_AWriterThatFailsAfterAPartOfItsWords_IsNoAnswerEvenWithAZeroExitAsync()
    {
        PlantGit("cat");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(10))
        {
            StandardInputWriter = async (stdin, ct) =>
            {
                await stdin.WriteAsync("partial\n"u8.ToArray(), ct);
                throw new IOException("the writer broke");
            },
        };

        GitReadException ex = await FailureWithinAsync(options);

        Assert.Equal(GitReadBreachKind.ReadFailure, ex.Kind);
        Assert.Contains("the writer broke", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_AWriterThatFailsOnAGitThatRefused_KeepsTheRefusalOfGitAsync()
    {
        PlantGit("cat > /dev/null\necho refused >&2\nexit 2");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(10))
        {
            StandardInputWriter = async (_, _) =>
            {
                await Task.Yield();
                throw new ObjectDisposedException("stdin");
            },
        };

        BoundedGit.GitRun run = await BoundedGit.RunAsync(_root, _status, options, Token);

        Assert.Equal(2, run.ExitCode);
        Assert.Equal("refused", run.SanitisedError);
    }

    [Fact]
    public async Task RunAsync_AWriterThatThrowsAnyOtherFailure_IsATypedFailureNotAPartialAnswerAsync()
    {
        PlantGit("cat");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(10))
        {
            StandardInputWriter = async (stdin, ct) =>
            {
                await stdin.WriteAsync("partial\n"u8.ToArray(), ct);
                throw new FormatException("the writer could not spell its words");
            },
        };

        GitReadException ex = await FailureWithinAsync(options);

        // One kind only: the fault leaves the pipe open, so cat neither exits nor closes its output before the run sees
        // the fault, and the 10 s deadline is far off - the failed write (InputWriteFailed) is the one breach left.
        Assert.Equal(GitReadBreachKind.ReadFailure, ex.Kind);
        Assert.Contains(
            "could not write git's standard input: the writer could not spell its words", ex.Message, StringComparison.Ordinal);
        _ = Assert.IsType<FormatException>(ex.InnerException);
    }

    [Fact]
    public async Task RunAsync_AWriterThatThrowsAnyOtherFailure_ClosesTheInputPipeAtTheEndOfTheRunAsync()
    {
        string ready = Path.Combine(_base, "ready");
        string ended = Path.Combine(_base, "ended");

        // An orphan outside the tree the run kills (its subshell exits at once) holds the read end of git's stdin - on fd
        // 3, since a background command's own stdin is /dev/null - and records how its cat ended: 0 at the end of the
        // input, 124 when the pipe stayed open until the timeout.
        PlantGit(
            "exec 3<&0\n"
            + $"( sh -c 'echo > \"$1\"; timeout 20 cat > /dev/null; echo $? > \"$2\"' sh '{ready}' '{ended}' <&3 > /dev/null 2>&1 3<&- & )\n"
            + "exec sleep 30");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(25))
        {
            StandardInputWriter = async (_, ct) =>
            {
                Assert.True(await AppearsWithinAsync(ready, TimeSpan.FromSeconds(10), ct), "the orphan reader never started");
                throw new FormatException("the writer could not spell its words");
            },
        };

        GitReadException ex = await FailureWithinAsync(options);

        Assert.Equal(GitReadBreachKind.ReadFailure, ex.Kind);
        Assert.True(
            await AppearsWithinAsync(ended, TimeSpan.FromSeconds(15), Token),
            "the pipe of git's stdin stayed open after the run ended on a failed write");
        Assert.Equal("0", (await File.ReadAllTextAsync(ended, Token)).Trim());
    }

    // Whether the file appears within the limit, looked for every 50 ms.
    private static async Task<bool> AppearsWithinAsync(string path, TimeSpan limit, CancellationToken ct)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (!File.Exists(path))
        {
            if (clock.Elapsed > limit)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), TimeProvider.System, ct);
        }

        return true;
    }

    [Fact]
    public async Task RunAsync_AWriterThatNeverEndsButHearsTheToken_IsRefusedAtTheDeadlineAsync()
    {
        PlantGit("cat");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(2))
        {
            StandardInputWriter = async (_, ct) => await Task.Delay(Timeout.Infinite, ct),
        };

        GitReadException ex = await FailureWithinAsync(options);

        Assert.Equal(GitReadBreachKind.Timeout, ex.Kind);
    }

    [Fact]
    public async Task RunAsync_AWriterThatNeverEndsAndIgnoresTheToken_IsRefusedAtTheDeadlineAsync()
    {
        PlantGit("cat");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(2))
        {
            StandardInputWriter = async (_, _) => await Task.Delay(Timeout.Infinite, CancellationToken.None),
        };

        GitReadException ex = await FailureWithinAsync(options);

        Assert.Equal(GitReadBreachKind.Timeout, ex.Kind);
    }

    [Fact]
    public async Task RunAsync_AWriterBlockedOnAPipeGitNeverReads_IsRefusedAtTheDeadlineAsync()
    {
        PlantGit("exec sleep 30");
        byte[] words = new byte[4 * 1024 * 1024];
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(2))
        {
            StandardInputWriter = async (stdin, ct) => await stdin.WriteAsync(words, ct),
        };

        GitReadException ex = await FailureWithinAsync(options);

        Assert.Equal(GitReadBreachKind.Timeout, ex.Kind);
    }

    [Fact]
    public async Task RunAsync_AWriterThatBlocksItsCallerOnAPipeGitNeverReads_IsRefusedAtTheDeadlineAsync()
    {
        PlantGit("exec sleep 60");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(2))
        {
            // The synchronous part of the writer blocks on the full pipe: one byte at a time, far past what a pipe holds.
            StandardInputWriter = (stdin, _) =>
            {
                for (int i = 0; i < 4 * 1024 * 1024; i++)
                {
                    stdin.WriteByte((byte)'x');
                }

                return Task.CompletedTask;
            },
        };

        GitReadException ex = await FailureWithinAsync(options);

        Assert.Equal(GitReadBreachKind.Timeout, ex.Kind);
    }
}
