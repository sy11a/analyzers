using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Arch.Cli;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// <see cref="JscpdRunner.RunAsync"/> and the scan list (0004 R-040, #287): the config's <c>path</c> array carries the sources, no positional scan root is passed.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class JscpdRunnerSourcesTests
{
    private static readonly JscpdPlatform _platform = new("test", "asset", "jscpd", "tarball", "executable");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A stand-in for jscpd that runs `prelude` (shell lines) first, records its arguments (one per line) and the `--config`
    // file next to itself, then writes an empty report into `--output`.
    private static string FakeJscpd(TempDirectory directory, string prelude = "")
    {
        string script = directory.WriteFile(
            "fake/jscpd",
            "#!/bin/sh\n"
            + prelude
            + "here=\"$(dirname \"$0\")\"\n"
            + ": > \"$here/argv.txt\"\n"
            + "prev=\n"
            + "for a in \"$@\"; do\n"
            + "  printf '%s\\n' \"$a\" >> \"$here/argv.txt\"\n"
            + "  case \"$prev\" in\n"
            + "    --config) cp \"$a\" \"$here/config.json\" ;;\n"
            + "    --output) printf '{\"duplicates\":[],\"statistics\":{}}' > \"$a/jscpd-report.json\" ;;\n"
            + "  esac\n"
            + "  prev=\"$a\"\n"
            + "done\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return script;
    }

    [Fact]
    public async Task RunAsync_PassesTheSourcesInTheConfigAndNoPositionalScanRootAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake jscpd is a POSIX shell script.");
        using TempDirectory directory = new();
        string executable = FakeJscpd(directory);
        string[] sources = [directory.Combine("A", "One.cs"), directory.Combine("B", "with \"quote\"", "Two.cs")];

        JscpdRunResult result = await JscpdRunner.RunAsync(_platform, executable, directory.Path, directory.Combine("temp"), sources, [], Token);

        Assert.True(result.Succeeded, result.FailureMessage);
        string[] arguments = await File.ReadAllLinesAsync(directory.Combine("fake", "argv.txt"), Token);
        Assert.Contains("--absolute", arguments, StringComparer.Ordinal);
        int minTokensIndex = Array.IndexOf(arguments, "--min-tokens");
        Assert.True(minTokensIndex >= 0, "--min-tokens is passed.");
        Assert.Equal("50", arguments[minTokensIndex + 1]);
        Assert.DoesNotContain(".", arguments, StringComparer.Ordinal);
        Assert.DoesNotContain("--ignore", arguments, StringComparer.Ordinal);
        using JsonDocument config = JsonDocument.Parse(await File.ReadAllTextAsync(directory.Combine("fake", "config.json"), Token));
        string[] paths = [.. config.RootElement.GetProperty("path").EnumerateArray().Select(static e => e.GetString()!)];
        Assert.Equal(sources, paths);
        Assert.False(config.RootElement.TryGetProperty("ignore", out _));
    }

    // One run of `executable` over the fixture's A/One.cs, from the fixture folder, that succeeds or fails as `succeeds` says.
    private static async Task<JscpdRunResult> RunOverOneSourceAsync(TempDirectory directory, string executable, bool succeeds)
    {
        string[] sources = [directory.Combine("A", "One.cs")];
        JscpdRunResult result = await JscpdRunner.RunAsync(_platform, executable, directory.Path, directory.Combine("temp"), sources, [], Token);
        Assert.Equal(succeeds, result.Succeeded);
        return result;
    }

    // #972, the shared factory's throw seen from one caller: the runner pre-checks the executable and answers its own failure
    // shape (the SY-JSCPD tool problem the caller maps it to) - never a bare-name start and never the factory's
    // ArgumentException out of the run. Reverting the pre-check lets that exception escape and the row errors.
    [Theory]
    [InlineData("jscpd")]
    [InlineData("fake/jscpd")]
    public async Task RunAsync_WithAnExecutableThatIsNotFullyQualified_FailsWithoutStartingAnythingAsync(string executable)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake jscpd is a POSIX shell script.");
        using TempDirectory directory = new();
        _ = FakeJscpd(directory);
        JscpdRunResult result = await RunOverOneSourceAsync(directory, executable, succeeds: false);

        Assert.Contains("not a fully qualified path", result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains(executable, result.FailureMessage, StringComparison.Ordinal);
        Assert.False(File.Exists(directory.Combine("fake", "argv.txt")), "the fake jscpd ran");
    }

    // #1481: jscpd's fd 0 is a pipe of its own, closed right after the start (JscpdRunner.TryStart), never the test host's
    // stdin. The fake runs the shared fd 0 probe (StandardInputProbe, linked from Sy11a.Gate.ProcessTests) before its report.
    // On origin/master (2cf21024b) the child held the host's fd 0 and the row fails; with the redirect but without the close
    // the pipe stays open and the probe's bounded read fails (exit 124).
    [Fact]
    public async Task RunAsync_GivesJscpdAnEmptyStandardInputOfItsOwnAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the fd 0 probe reads /proc");
        using TempDirectory directory = new();
        StandardInputProbe probe = new(directory.Path);
        string executable = FakeJscpd(directory, probe.Script);
        _ = await RunOverOneSourceAsync(directory, executable, succeeds: true);

        await probe.AssertEmptyPipeOfItsOwnAsync(Token);
    }

    [Fact]
    public async Task RunAsync_WithNoSourcesReturnsAnEmptyReportWithoutStartingJscpdAsync()
    {
        using TempDirectory directory = new();
        string neverStarted = directory.Combine("missing", "jscpd");

        JscpdRunResult result = await JscpdRunner.RunAsync(_platform, neverStarted, directory.Path, directory.Combine("temp"), [], [], Token);

        Assert.True(result.Succeeded, result.FailureMessage);
        Assert.NotNull(result.Report);
        Assert.Null(result.Report.Duplicates);
        Assert.False(Directory.Exists(directory.Combine("temp")));
    }
}
