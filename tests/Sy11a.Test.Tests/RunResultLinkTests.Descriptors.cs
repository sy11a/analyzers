using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

/// <summary>
/// The descriptor read under the results reads (#1041, #1044): the TRX is read through the gate's one link-safe read of
/// an untrusted tree, which refuses a file with a second name — a hard link the symlink walk cannot see — and reads an
/// honest file from the descriptor it checked.
/// </summary>
public sealed partial class RunResultLinkTests
{
    // A hard link where the TRX is read: the symlink walk finds nothing (a hard link IS the file), the file is regular
    // and under the bound, and a plain read quoted the other name's bytes into the report. The read refuses a results
    // file with a second name: the honest writers write one name.
    [Fact]
    public async Task A_trx_planted_as_a_hard_link_reports_syt_run_and_quotes_nothing_of_the_other_nameAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        using TempDirectory repo = new();
        using TempDirectory outside = new();
        string secret = outside.WriteFile("secret.trx", FailedTrx("Secret.Leak"));

        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-hard-link.sh",
            $"""
            ln {secret} "$2/Foo.Tests.trx" || exit 9
            exit 2
            """);

        Assert.Empty(run.FirstRunTrxResults);
        Assert.Empty(findings);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.StartsWith("could not read the TRX of Foo.Tests: ", problem.Message, StringComparison.Ordinal);
        Assert.Contains("Foo.Tests.trx has more than one hard link", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret.Leak", problem.Message, StringComparison.Ordinal);
    }

    // The normal case through the new read, directly: an honest results file below the root is read whole, with the
    // BOM an honest writer may put in front of the XML stripped.
    [Fact]
    public void An_honest_results_file_is_read_whole_and_its_bom_is_stripped()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the link-safe read is Linux's libc");
        using TempDirectory repo = new();
        string trx = repo.WriteFile(Path.Combine("run", "001-Foo.Tests", "Foo.Tests.trx"), "\uFEFF<TestRun />");

        RunResultRead read = RunResultFile.TryRead(trx, repo.Path, RunResultFile.MaxTrxFileBytes);

        Assert.Null(read.Refusal);
        Assert.Equal("<TestRun />", read.Text);
    }
}
