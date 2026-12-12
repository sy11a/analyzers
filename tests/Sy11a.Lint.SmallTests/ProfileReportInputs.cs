using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// What the <see cref="ProfileReportBuilder"/> test classes hand to the builder and check on its report: a working-tree
/// change at one fixed commit, findings with one message, the check report around them, and the assertions on the run's outcome.
/// </summary>
internal static class ProfileReportInputs
{
    internal const string Sha = "0123456789abcdef0123456789abcdef01234567";

    internal static WorkingTreeChange Change(Dictionary<string, ChangedFileLines> files)
        => new("main", Sha, new ChangedLines(new Dictionary<string, ChangedFileLines>(files, StringComparer.Ordinal), NoRepositoryRoot.Value));

    // The change touches the whole of one file: a new or untracked file.
    internal static WorkingTreeChange WholeFile(string path)
        => Change(new(StringComparer.Ordinal) { [path] = new(WholeFile: true, []) });

    // The change touches the lines first..last of one edited file.
    internal static WorkingTreeChange Lines(string path, int first, int last)
        => Change(new(StringComparer.Ordinal) { [path] = new(WholeFile: false, [new ChangedLineRange(first, last)]) });

    internal static Finding Finding(string rule, string path, int line, int startColumn, int endColumn, string[] projects)
        => new(rule, "error", "Member can be static", path, line, startColumn, line, endColumn, projects, ["net10.0"]);

    internal static CheckReport CheckOf(Finding[] findings)
        => new(CheckStatus.Findings, findings.Length, [], findings, [], []);

    // A run with failing findings and no problem: status "findings", exit 1.
    internal static void AssertFindings(ProfileReport report)
    {
        Assert.Equal("findings", report.Status);
        Assert.Equal(1, report.ExitCode);
    }

    // A run a problem stopped: status "error", exit 2.
    internal static void AssertError(ProfileReport report)
    {
        Assert.Equal("error", report.Status);
        Assert.Equal(2, report.ExitCode);
    }

    // A clean run: status "clean", exit 0 and nothing failing.
    internal static void AssertClean(ProfileReport report)
    {
        Assert.Equal("clean", report.Status);
        Assert.Equal(0, report.ExitCode);
        Assert.Empty(report.Failing);
    }
}
