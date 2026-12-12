using Sy11a.Gate;
using Sy11a.Lint.Tests;

namespace Sy11a.Arch.Tests;

/// <summary>
/// #1368 C8: `sy11a-arch check` with SY11A_PHASE_TIMINGS=1 writes its phase lines to stderr, and its reports are the bytes a
/// run with the switch off writes; a default run's stderr has no phase line.
/// </summary>
public sealed class ArchPhaseTimingTests
{
    private static readonly string[] _fullPhases = ["workspace", "coupling", "rules", "clones", "sections"];

    [Fact]
    public async Task Check_WithTheSwitch_WritesThePhaseLinesAndTheSameReportsAsync()
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.LayeredWithManifest(directory);
        string reports = directory.Combine("artifacts", "sy11a-arch");

        CommandRun on = await CommandRunner.RunAsync("dotnet", [ArchTool.ToolPath, "check", "--full", solution], directory.Path, Timings("1"), TestContext.Current.CancellationToken);
        Dictionary<string, byte[]> onReports = Collect(reports);
        CommandRun off = await CommandRunner.RunAsync("dotnet", [ArchTool.ToolPath, "check", "--full", solution], directory.Path, Timings(string.Empty), TestContext.Current.CancellationToken);
        Dictionary<string, byte[]> offReports = Collect(reports);

        Assert.True(on.ExitCode is 0 && off.ExitCode is 0, on.Describe() + off.Describe());
        PhaseLines.AssertOnlyWithTheSwitch(on.Error, off.Error, _fullPhases);
        Assert.Equal(off.Output, on.Output);
        AssertSameReports(onReports, offReports);
    }

    private static void AssertSameReports(Dictionary<string, byte[]> on, Dictionary<string, byte[]> off)
    {
        Assert.NotEmpty(on);
        Assert.Contains(on.Keys, name => name.EndsWith(".sarif", StringComparison.Ordinal));
        Assert.Equal(off.Keys.Order(StringComparer.Ordinal), on.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.All(on, report => Assert.True(report.Value.AsSpan().SequenceEqual(off[report.Key]), report.Key + " differs with the switch on"));
    }

    private static Dictionary<string, string> Timings(string value)
        => new(StringComparer.Ordinal) { [PhaseTiming.SwitchVariable] = value };

    // Every report file of the run, by its path below the report folder, read before the next run overwrites it.
    private static Dictionary<string, byte[]> Collect(string reports)
    {
        return Directory.EnumerateFiles(reports, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(reports, path), path => File.ReadAllBytes(path), StringComparer.Ordinal);
    }
}
