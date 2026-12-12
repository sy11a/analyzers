using Sy11a.Gate;
using Sy11a.Test.Cli;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

/// <summary>
/// The other arms of the link-safe reads of a run (#884): the file that is not there, the file the run wrote and then
/// removed, the file past the kind's bound, the TRX that is not XML, the exit code the read does not answer for, the
/// mutation report that is not there, the kind of a planted file that is neither a link nor a FIFO, the file the run
/// left unreadable, and the way the read cannot inspect. The rows plant through the run itself where the run is the
/// adversary, and directly where the directory is. A missing file is never a problem — it is the caller's own
/// no-file handling — and a kind the read does not accept, a file past its bound, or a way it cannot inspect, is a
/// refusal that names why.
/// </summary>
public sealed partial class RunResultLinkTests
{
    // The run wrote no TRX at all: the read finds the file gone, which is the
    // missing answer and never a refusal. The caller's own no-file handling
    // runs, so the failed project is the project's own failure and the read
    // is no run problem.
    [Fact]
    public async Task A_trx_the_run_never_wrote_is_the_missing_answer_and_never_a_run_problemAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        using TempDirectory repo = new();

        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-no-trx.sh",
            """
            exit 2
            """);

        Assert.Empty(run.FirstRunTrxResults);
        Assert.Empty(problems);
        Finding finding = Assert.Single(findings);
        Assert.Equal("SYT-FAIL", finding.RuleId);
        Assert.StartsWith("Foo.Tests failed", finding.Message, StringComparison.Ordinal);
    }

    // The TRX the run wrote and then removed: the file is there when the run
    // writes it and gone when the read comes, so the read finds the missing
    // answer — no TRX, and never a refusal. The failed project is the
    // project's own failure and the read is no run problem.
    [Fact]
    public async Task A_trx_the_run_wrote_and_then_removed_is_the_missing_answer_and_never_a_run_problemAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        using TempDirectory repo = new();

        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-removed-trx.sh",
            """
            printf '%s' '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results /></TestRun>' > "$2/Foo.Tests.trx"
            rm "$2/Foo.Tests.trx"
            exit 2
            """);

        Assert.Empty(run.FirstRunTrxResults);
        Assert.Empty(problems);
        Finding finding = Assert.Single(findings);
        Assert.Equal("SYT-FAIL", finding.RuleId);
        Assert.StartsWith("Foo.Tests failed", finding.Message, StringComparison.Ordinal);
    }

    // A TRX past the TRX bound: the lstat knows the size before the file is
    // opened, so the read refuses the file instead of quoting it — the run
    // problem of the project, the same refusal a link or a FIFO is. The file
    // is planted sparse (a hole of the bound's size), so the row costs no
    // disk.
    [Fact]
    public async Task A_trx_past_the_bound_refuses_it_instead_of_reading_itAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        using TempDirectory repo = new();

        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-oversize-trx.sh",
            $"""
            truncate -s {RunResultFile.MaxTrxFileBytes + 1} "$2/Foo.Tests.trx"
            exit 2
            """);

        Assert.Empty(run.FirstRunTrxResults);
        Assert.Empty(findings);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.StartsWith("could not read the TRX of Foo.Tests: ", problem.Message, StringComparison.Ordinal);
        Assert.Contains($"past the {RunResultFile.MaxTrxFileBytes}-byte bound", problem.Message, StringComparison.Ordinal);
    }

    // The TRX is there and names a failed test, but it is not well-formed XML:
    // the read cannot parse it, so it is no TRX at all. The project fails as a
    // whole — never by a test of the untrusted tail — and a file that could
    // not be parsed is still no run problem.
    [Fact]
    public async Task A_trx_that_is_not_xml_is_no_trx_and_the_project_fails_as_a_wholeAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        using TempDirectory repo = new();

        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-broken-trx.sh",
            """
            printf '%s' '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results><UnitTestResult testName="Ns.Tests.M" outcome="Failed" />' > "$2/Foo.Tests.trx"
            exit 2
            """);

        Assert.Empty(run.FirstRunTrxResults);
        Assert.Empty(problems);
        Finding finding = Assert.Single(findings);
        Assert.Equal("SYT-FAIL", finding.RuleId);
        Assert.StartsWith("Foo.Tests failed", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Ns.Tests.M", finding.Message, StringComparison.Ordinal);
    }

    // The run wrote a TRX that names a failed test and exited with a code the
    // read does not answer for: the TRX is never read at all, so the failure
    // is the project's exit code and never a test of the tail.
    [Fact]
    public async Task A_run_that_exits_with_another_code_never_reads_its_trxAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        using TempDirectory repo = new();

        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-exit-one.sh",
            """
            cat > "$2/Foo.Tests.trx" <<'TRX'
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results><UnitTestResult testId="11111111-1111-1111-1111-111111111111" testName="Ns.Tests.M" outcome="Failed" /></Results><TestDefinitions><UnitTest id="11111111-1111-1111-1111-111111111111"><TestMethod className="Ns.Tests" name="M" /></UnitTest></TestDefinitions></TestRun>
            TRX
            exit 1
            """);

        Assert.Empty(run.FirstRunTrxResults);
        Assert.Empty(findings);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("Foo.Tests exited with code 1", problem.Message, StringComparison.Ordinal);
    }

    // A directory where the TRX is read: the walk finds no link, the lstat
    // names the kind, and the read refuses a file that is not a regular one —
    // the refusal is the project's run stop, as any other refused read is.
    [Fact]
    public async Task A_trx_planted_as_a_directory_refuses_it_by_its_kindAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        using TempDirectory repo = new();

        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-directory.sh",
            """
            mkdir "$2/Foo.Tests.trx"
            exit 2
            """);

        Assert.Empty(run.FirstRunTrxResults);
        Assert.Empty(findings);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.StartsWith("could not read the TRX of Foo.Tests: ", problem.Message, StringComparison.Ordinal);
        Assert.Contains("Foo.Tests.trx is a directory, not a regular file", problem.Message, StringComparison.Ordinal);
    }

    // The TRX the run left unreadable: the lstat still answers (the file is
    // there and its size is known), but the open is refused, and a read that
    // did not happen is a refusal — never a silent "no TRX" the mapper would
    // read as a project that failed.
    [Fact]
    public async Task A_trx_the_run_left_unreadable_refuses_the_read_with_the_reasonAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process reads a file with mode 000");
        using TempDirectory repo = new();

        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-unreadable.sh",
            """
            cat > "$2/Foo.Tests.trx" <<'TRX'
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results /></TestRun>
            TRX
            chmod 000 "$2/Foo.Tests.trx"
            exit 2
            """);

        Assert.Empty(run.FirstRunTrxResults);
        Assert.Empty(findings);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.StartsWith("could not read the TRX of Foo.Tests: ", problem.Message, StringComparison.Ordinal);
        Assert.Contains("Foo.Tests.trx cannot be read:", problem.Message, StringComparison.Ordinal);
    }

    // A dangling link where the TRX is read: the walk refuses a link before
    // anything is opened, and a link whose target is not there is refused the
    // same way as a link to a file that is — the read never looks at the
    // target, so a target that is gone changes nothing.
    [Fact]
    public async Task A_trx_planted_as_a_dangling_link_refuses_it_before_anything_is_openedAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        using TempDirectory repo = new();

        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-dangling.sh",
            """
            ln -s /tmp/sy11a-no-such-target "$2/Foo.Tests.trx"
            exit 2
            """);

        Assert.Empty(run.FirstRunTrxResults);
        Assert.Empty(findings);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("Foo.Tests.trx is a symbolic link", problem.Message, StringComparison.Ordinal);
    }

    // A socket where a coverage report is read: the enumeration finds it (it
    // is not a directory), the lstat names the kind, and the read refuses it
    // — a socket is no report, and the refusal is the SYT-RUN of the R-080
    // pass.
    [Fact]
    public void A_coverage_report_planted_as_a_socket_refuses_it_by_its_kind()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a Unix domain socket is Linux behaviour");
        using TempDirectory repo = new();
        string run = repo.Combine("run", "001-Lib.Tests");
        _ = Directory.CreateDirectory(run);
        MakeSocket(Path.Combine(run, "coverage.cobertura.1.xml"));

        (List<Finding> findings, List<ToolProblem> problems) = EvaluateCoverage(repo, run);

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("coverage.cobertura.1.xml is a socket, not a regular file", problem.Message, StringComparison.Ordinal);
        Finding finding = Assert.Single(findings);
        Assert.Equal("SYT-COVERAGE", finding.RuleId);
    }

    // The coverage report the run never wrote — or wrote and that vanished before the read: the missing answer is
    // silent, never a SYT-RUN problem, and the rules see zero reports, which is the one SYT-COVERAGE note.
    [Fact]
    public void A_coverage_report_that_is_not_there_is_silent_and_the_note_answers()
    {
        using TempDirectory repo = new();
        string run = repo.Combine("run", "001-Lib.Tests");
        _ = Directory.CreateDirectory(run);

        (List<Finding> findings, List<ToolProblem> problems) = EvaluateCoverage(repo, run);

        Assert.Empty(problems);
        Finding finding = Assert.Single(findings);
        Assert.Equal("SYT-COVERAGE", finding.RuleId);
        Assert.Equal("note", finding.Level);
        Assert.Equal("no coverage report was found in any test run directory; changed-lines coverage was not measured", finding.Message);
        Assert.Equal("src/Lib/A.cs", finding.Path);
    }

    // The retry that wrote no TRX: the flaky retry is planned off the first
    // run's failed test, the retry's own file is not there, and the missing
    // answer is no TRX — the failed test stays SYT-FAIL (never SYT-FLAKY over
    // a file the read did not find), and the read is no run problem.
    [Fact]
    public async Task A_retry_that_wrote_no_trx_keeps_the_failure_syt_fail_and_is_no_run_problemAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        using TempDirectory repo = new();

        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-retry-without-trx.sh",
            """
            case "$2" in
              */retry) exit 2 ;;
            esac
            cat > "$2/Foo.Tests.trx" <<'TRX'
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results><UnitTestResult testId="11111111-1111-1111-1111-111111111111" testName="Ns.Tests.M" outcome="Failed" /></Results><TestDefinitions><UnitTest id="11111111-1111-1111-1111-111111111111"><TestMethod className="Ns.Tests" name="M" /></UnitTest></TestDefinitions></TestRun>
            TRX
            exit 2
            """);

        TrxTestResult first = Assert.Single(run.FirstRunTrxResults);
        Assert.Equal("Ns.Tests.M", first.MethodKey);
        Assert.Empty(problems);
        Finding finding = Assert.Single(findings);
        Assert.Equal("SYT-FAIL", finding.RuleId);
        Assert.StartsWith("Ns.Tests.M failed", finding.Message, StringComparison.Ordinal);
    }

    // The mutate twin of the missing TRX: the Stryker run left no report at
    // all, so the read finds the file gone and the pair is the mutate
    // tool-failure — the `sy11a-test` stderr line the mutate flow reports.
    [Fact]
    public async Task A_mutation_report_that_is_not_there_is_the_mutate_tool_failureAsync()
    {
        using TempDirectory repo = new();

        (MutationRunResult? result, string stderr) = await ReadPlantedMutationReportAsync(repo, _ => { });

        Assert.Null(result);
        Assert.StartsWith("sy11a-test: Stryker report not found at ", stderr, StringComparison.Ordinal);
        Assert.Contains("mutation-report.json", stderr, StringComparison.Ordinal);
    }

    // The pair run itself: the report read is reached from the pair run, and
    // a Stryker that exits non-zero is the tool failure the mutate flow
    // reports. The read of the report never happens, and the pair outcome is
    // the tool failure and never a run.
    [Fact]
    public async Task The_pair_run_reaches_the_report_read_and_a_failed_stryker_is_the_tool_failureAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the stand-in for Stryker is /bin/false");
        using TempDirectory repo = new();
        _ = Directory.CreateDirectory(Path.Combine(repo.Path, "tests", "Foo.Tests"));
        TestProject project = MediumProject(repo.Path, Path.Combine(repo.Path, "tests", "Foo.Tests", "Foo.Tests.dll"));

        (MutateCommand.PairOutcome outcome, string stderr) = await StderrCapture.RunAsync(
            async () => await StrykerPairRun.RunAsync(
                project,
                "/repo/src/Prod/Prod.csproj",
                patterns: ["src/Prod/A.cs"],
                hardTimeout: null,
                repositoryRoot: repo.Path,
                strykerExecutablePath: "/bin/false",
                strykerVersionDirectory: repo.Combine("stryker", "1.0.0"),
                tempRoot: repo.Combine("tmp"),
                TestContext.Current.CancellationToken));

        Assert.Equal(MutateCommand.PairOutcomeKind.ToolFailure, outcome.Kind);
        Assert.Null(outcome.Result);
        Assert.Contains("sy11a-test: Stryker exited 1 for Foo.Tests", stderr, StringComparison.Ordinal);
    }

    // A mutation report past the mutation report's bound: the lstat knows the size before the file is opened, so the
    // read refuses the file instead of reading it — the mutate tool failure, with the bound named. The file is
    // planted sparse (a hole of the bound's size), so the row costs no disk.
    [Fact]
    public async Task A_mutation_report_past_the_bound_refuses_instead_of_reading_it_allAsync()
    {
        using TempDirectory repo = new();

        (MutationRunResult? result, string stderr) = await ReadPlantedMutationReportAsync(
            repo, report =>
            {
                using FileStream oversized = new(report, FileMode.CreateNew, FileAccess.Write);
                oversized.SetLength(RunResultFile.MaxMutationReportFileBytes + 1);
            });

        Assert.Null(result);
        Assert.StartsWith("sy11a-test: could not read Stryker report at ", stderr, StringComparison.Ordinal);
        Assert.Contains($"past the {RunResultFile.MaxMutationReportFileBytes}-byte bound", stderr, StringComparison.Ordinal);
    }

    // The way to the file the read cannot inspect: a loop of links above the
    // trusted root is a way the walk does not walk, and the read fails closed
    // on it — it treats the file as a link and refuses it, rather than
    // opening a path it could not check.
    [Fact]
    public void A_way_the_read_cannot_inspect_fails_closed_and_refuses_the_file()
    {
        using LinkLab lab = LinkLab.With("dir-link {H}/a -> {H}/b; dir-link {H}/b -> {H}/a");

        RunResultRead read = RunResultFile.TryRead(
            lab.Resolve("{H}/a/run.trx"),
            lab.Resolve("{R}"),
            RunResultFile.MaxTrxFileBytes);

        Assert.Null(read.Text);
        Assert.NotNull(read.Refusal);
        Assert.Contains("the way to it cannot be inspected; the read treats it as a link", read.Refusal, StringComparison.Ordinal);
    }

    // A results file spelled outside the run directory is refused, and the refusal names the file and the
    // directory it is outside of, not just a bare path (#1220).
    [Fact]
    public void A_file_outside_the_run_directory_is_refused_naming_the_file_and_the_directory()
    {
        using TempDirectory repo = new();
        using TempDirectory elsewhere = new();
        string stray = elsewhere.WriteFile("stray.trx", "<TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\" />");

        RunResultRead read = RunResultFile.TryRead(stray, repo.Path, RunResultFile.MaxTrxFileBytes);

        Assert.Null(read.Text);
        Assert.Equal($"{stray} is outside the run directory {repo.Path}; the read refuses it", read.Refusal);
    }

    // The file another handle holds with no sharing: the walk finds no link, the lstat clears a regular file under
    // the bound, and the open still fails — a read that did not happen is a refusal, never the missing answer.
    [Fact]
    public void A_file_another_handle_will_not_share_refuses_the_read()
    {
        using TempDirectory repo = new();
        string held = repo.WriteFile("held.trx", "<TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\" />");
        using FileStream holder = new(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        RunResultRead read = RunResultFile.TryRead(held, repo.Path, RunResultFile.MaxTrxFileBytes);

        Assert.Null(read.Text);
        Assert.NotNull(read.Refusal);
        Assert.Contains("cannot be read:", read.Refusal, StringComparison.Ordinal);
    }

    // The maintainer's ruling on #1035 (option 2): the rows above cover the reachable arms, while the
    // host-limitation refusal, the libc-variance catches of the lstat and the vanish-between-lstat-and-open windows
    // no row can plant stay cold on purpose as the portability contract (the #827 Windows-only precedent).

    // A Unix domain socket, made the way the host makes one: libc's socket
    // and bind, in the shape of the FIFO rows' import. The BCL's socket API
    // is banned in the small tier (R-023), and the socket file is a file kind
    // the read has to name.
    private static void MakeSocket(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a Unix domain socket is Linux behaviour");
        Assert.SkipUnless(BitConverter.IsLittleEndian, "the socket address family is written in the host's byte order");
        Assert.SkipWhen(path.Length >= 100, "the socket path is too long for the host's socket address");

        byte[] pathBytes = System.Text.Encoding.UTF8.GetBytes(path);
        byte[] address = new byte[2 + pathBytes.Length + 1];
        address[0] = 1; // AF_UNIX, the family in the host's byte order
        pathBytes.CopyTo(address, 2);
        int descriptor = UnsafeNativeMethods.Socket(AfUnix, SockStream, 0);
        try
        {
            Assert.True(descriptor >= 0, "libc's socket did not answer");
            Assert.Equal(0, UnsafeNativeMethods.Bind(descriptor, address, address.Length));
        }
        finally
        {
            _ = UnsafeNativeMethods.Close(descriptor);
        }
    }

    private const int AfUnix = 1;

    private const int SockStream = 1;
}
