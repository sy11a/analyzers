using System.Globalization;
using System.Runtime.InteropServices;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

/// <summary>
/// The results directory is the sandbox's one writable bind (#884): a run can leave a symlink to a file elsewhere on the
/// host, or a FIFO, where the TRX or a Cobertura report is read. Every read after the run goes through the link-safe
/// <c>RunResultFile</c>: a planted link reports SYT-RUN for the project and quotes nothing of the target, a planted FIFO
/// refuses fast instead of blocking the read forever, and a file past the kind's bound refuses instead of being read.
/// The TRX rows plant through the run itself — the script the "test process" is stands in the adversary's place, exactly
/// where the sandboxed test writes from. The mutate twin holds the Stryker per-run directory, that sandbox's own writable
/// bind: the mutation report read goes through the same <c>RunResultFile</c>, and a planted link or FIFO there is the
/// mutate tool-failure, again quoting nothing of the target.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed partial class RunResultLinkTests
{
    private const string Ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    private const string IdOne = "11111111-1111-1111-1111-111111111111";

    // The stand-in of the test process: /bin/sh runs the "target assembly" as a
    // script with MTP's arguments ($1 --results-directory, $2 the directory),
    // so the script is what the sandboxed test is — a process that writes into
    // its one writable bind and exits 2.
    private const string Sh = "/bin/sh";

    private static TestProject MediumProject(string root, string targetPath)
    {
        Assert.True(TierLimits.TryGet("medium", out TestTierLimit limit));
        string directory = Path.Combine(root, "tests", "Foo.Tests");
        return new TestProject(
            "Foo.Tests",
            Path.Combine(directory, "Foo.Tests.csproj"),
            "tests/Foo.Tests/Foo.Tests.csproj",
            targetPath,
            limit);
    }

    private static async Task<(ProjectRun Run, List<Finding> Findings, List<ToolProblem> Problems)> RunPlantedAsync(
        TempDirectory repo, string scriptName, string scriptText)
    {
        string script = repo.WriteFile(Path.Combine("tests", "Foo.Tests", scriptName), scriptText);
        List<Finding> findings = [];
        List<ToolProblem> problems = [];
        IReadOnlyList<ProjectRun> runs = await TestRunner.RunAsync(
            [MediumProject(repo.Path, script)],
            repo.Path,
            Sh,
            touchedTestKeys: null,
            findings,
            problems,
            TestContext.Current.CancellationToken);
        return (Assert.Single(runs), findings, problems);
    }

    [Fact]
    public async Task A_trx_planted_as_a_link_reports_syt_run_quotes_nothing_of_the_target_and_stops_the_projectAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        using TempDirectory repo = new();
        using TempDirectory outside = new();
        // A TRX the report would love to quote: a failed test whose name is the
        // leak a followed link would carry into the report.
        string secret = outside.WriteFile("secret.trx", FailedTrx("Secret.Leak"));

        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-link.sh",
            $"""
            ln -s {secret} "$2/Foo.Tests.trx"
            exit 2
            """);

        Assert.Empty(run.FirstRunTrxResults);
        Assert.Empty(findings);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.StartsWith("could not read the TRX of Foo.Tests: ", problem.Message, StringComparison.Ordinal);
        Assert.Contains("Foo.Tests.trx is a symbolic link", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret.Leak", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_trx_planted_as_a_fifo_refuses_fast_and_reports_syt_runAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        using TempDirectory repo = new();

        // The row returning at all is the point: the read refuses the FIFO
        // instead of blocking on its open forever.
        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-fifo.sh",
            """
            mkfifo "$2/Foo.Tests.trx"
            exit 2
            """);

        Assert.Empty(run.FirstRunTrxResults);
        Assert.Empty(findings);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.StartsWith("could not read the TRX of Foo.Tests: ", problem.Message, StringComparison.Ordinal);
        Assert.Contains("Foo.Tests.trx is a FIFO, not a regular file", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_retry_trx_planted_as_a_link_reports_syt_run_and_the_failure_stays_syt_failAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the planted run goes through /bin/sh");
        using TempDirectory repo = new();
        using TempDirectory outside = new();
        string secret = outside.WriteFile("secret.retry.trx", PassedTrx("Secret.Leak"));

        // The first run writes an honest TRX with one failed, keyed test, so
        // the flaky retry runs; the retry plants the link where its TRX is
        // read. The unread retry must not turn the failure SYT-FLAKY.
        (ProjectRun run, List<Finding> findings, List<ToolProblem> problems) = await RunPlantedAsync(
            repo,
            "plant-retry.sh",
            $"""
            case "$2" in
              */retry) ln -s {secret} "$2/Foo.Tests.retry.trx"; exit 2 ;;
            esac
            cat > "$2/Foo.Tests.trx" <<'TRX'
            <TestRun xmlns="{Ns}"><Results><UnitTestResult testId="{IdOne}" testName="Ns.Tests.M" outcome="Failed" /></Results><TestDefinitions><UnitTest id="{IdOne}"><TestMethod className="Ns.Tests" name="M" /></UnitTest></TestDefinitions></TestRun>
            TRX
            exit 2
            """);

        TrxTestResult first = Assert.Single(run.FirstRunTrxResults);
        Assert.Equal("Ns.Tests.M", first.MethodKey);
        Finding finding = Assert.Single(findings);
        Assert.Equal("SYT-FAIL", finding.RuleId);
        Assert.StartsWith("Ns.Tests.M failed", finding.Message, StringComparison.Ordinal);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.StartsWith("could not read the retry TRX of Foo.Tests: ", problem.Message, StringComparison.Ordinal);
        Assert.Contains("Foo.Tests.retry.trx is a symbolic link", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret.Leak", problem.Message, StringComparison.Ordinal);
    }

    // The coverage reads go through the same link-safe shape; these rows plant
    // directly, the way a FIFO or a link sits in the directory when the
    // enumeration finds it.
    private static readonly string[] _headProjects = ["src/Lib/Lib.csproj", "src/Lib.Tests/Lib.Tests.csproj"];

    private static readonly string[] _solutionProjects = ["src/Lib", "src/Lib.Tests"];

    private static (List<Finding> Findings, List<ToolProblem> Problems) EvaluateCoverage(TempDirectory repo, string run)
    {
        List<TestProject> testProjects =
        [
            new TestProject(
                "Lib.Tests",
                "/abs/src/Lib.Tests/Lib.Tests.csproj",
                "src/Lib.Tests/Lib.Tests.csproj",
                "/abs/bin/Lib.Tests.dll",
                new TestTierLimit("small", 5, "5m")),
        ];
        ChangedLines changed = new(
            new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
            {
                ["src/Lib/A.cs"] = new ChangedFileLines(WholeFile: true, []),
            }, NoRepositoryRoot.Value);
        List<Finding> findings = [];
        List<ToolProblem> problems = [];
        CoverageReportReader.Evaluate(
            [run], repo.Path, changed, testProjects, _headProjects, _solutionProjects, findings, problems);
        return (findings, problems);
    }

    [Fact]
    public void A_coverage_report_planted_as_a_link_reports_syt_run_and_quotes_nothing_of_the_target()
    {
        using TempDirectory repo = new();
        string run = repo.Combine("run", "001-Lib.Tests");
        _ = Directory.CreateDirectory(run);
        string secret = repo.WriteFile("secret-coverage.xml", "<coverage>SECRET-COVERAGE-BYTES</coverage>");
        TestLinks.FileLink(Path.Combine(run, "coverage.cobertura.1.xml"), secret);

        (List<Finding> findings, List<ToolProblem> problems) = EvaluateCoverage(repo, run);

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("coverage.cobertura.1.xml is a symbolic link", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-COVERAGE-BYTES", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, problem.Message, StringComparison.Ordinal);
        Finding finding = Assert.Single(findings);
        Assert.Equal("SYT-COVERAGE", finding.RuleId);
    }

    [Fact]
    public void A_coverage_report_planted_as_a_fifo_refuses_fast_without_hanging()
    {
        using TempDirectory repo = new();
        string run = repo.Combine("run", "001-Lib.Tests");
        _ = Directory.CreateDirectory(run);
        MakeFifo(Path.Combine(run, "coverage.cobertura.1.xml"));

        (List<Finding> findings, List<ToolProblem> problems) = EvaluateCoverage(repo, run);

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("coverage.cobertura.1.xml is a FIFO, not a regular file", problem.Message, StringComparison.Ordinal);
        Finding finding = Assert.Single(findings);
        Assert.Equal("SYT-COVERAGE", finding.RuleId);
    }

    [Fact]
    public void A_coverage_report_past_the_bound_refuses_instead_of_reading_it_all()
    {
        using TempDirectory repo = new();
        string run = repo.Combine("run", "001-Lib.Tests");
        _ = Directory.CreateDirectory(run);
        string report = Path.Combine(run, "coverage.cobertura.1.xml");
        using (FileStream oversized = new(report, FileMode.CreateNew, FileAccess.Write))
        {
            oversized.SetLength(RunResultFile.MaxCoberturaFileBytes + 1);
        }

        (List<Finding> findings, List<ToolProblem> problems) = EvaluateCoverage(repo, run);

        string bound = RunResultFile.MaxCoberturaFileBytes.ToString(CultureInfo.InvariantCulture);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains($"past the {bound}-byte bound", problem.Message, StringComparison.Ordinal);
    }

    // The mutate twin of the rows above (#884, review r884): the
    // per-run directory of a Stryker run is that sandbox's one
    // writable bind, and inside the sandbox run the repository's own
    // test hosts — the same adversary. These rows plant directly, the
    // way the coverage rows do: the pair-run entry would need a
    // Stryker process, and the planted bytes sit exactly where the
    // report read looks either way. A refusal is the null RunAsync
    // maps to the pair's ToolFailure, with the `sy11a-test` stderr
    // line the mutate tool failure is reported by.
    private static async Task<(MutationRunResult? Result, string Stderr)> ReadPlantedMutationReportAsync(
        TempDirectory repo, Action<string> plant)
    {
        string runDirectory = repo.Combine("run");
        string outputDirectory = Path.Combine(runDirectory, "out");
        _ = Directory.CreateDirectory(Path.Combine(outputDirectory, "reports"));
        plant(Path.Combine(outputDirectory, "reports", "mutation-report.json"));
        using StderrScope stderr = new();
        MutationRunResult? result = await StrykerPairRun.ReadStrykerReportAsync(
            new StrykerRunResult(ExitCode: 0, Output: "Stryker exited cleanly", HardKilled: false),
            "Foo.Tests",
            "/repo/src/Prod/Prod.csproj",
            "medium",
            hardTimeout: null,
            outputDirectory,
            runDirectory,
            repo.Path);
        return (result, stderr.Stderr);
    }

    [Fact]
    public async Task A_mutation_report_planted_as_a_link_is_the_mutate_tool_failure_and_quotes_nothing_of_the_targetAsync()
    {
        using TempDirectory repo = new();
        using TempDirectory outside = new();
        // A report the Markdown would love to quote: a mutant whose
        // source and replacement are the leak a followed link would
        // carry into mutate.json and the report.
        string secret = outside.WriteFile(
            "secret-mutation-report.json",
            """{"files":{"/repo/src/Prod/A.cs":{"source":"SECRET-SOURCE-BYTES\n","mutants":[{"mutatorName":"Secret.Leak","replacement":"SECRET-REPLACEMENT","status":"Survived","location":{"start":{"line":1,"column":1},"end":{"line":1,"column":2}}}]}}}""");

        (MutationRunResult? result, string stderr) = await ReadPlantedMutationReportAsync(
            repo, report => TestLinks.FileLink(report, secret));

        Assert.Null(result);
        Assert.StartsWith("sy11a-test: could not read Stryker report at ", stderr, StringComparison.Ordinal);
        Assert.Contains("mutation-report.json is a symbolic link", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-SOURCE-BYTES", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-REPLACEMENT", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret.Leak", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_mutation_report_planted_as_a_fifo_refuses_fast_without_hangingAsync()
    {
        using TempDirectory repo = new();

        // The row returning at all is the point: the read refuses the
        // FIFO instead of blocking on its open forever — the run's
        // hang guard is over, only this refusal answers the pipe.
        (MutationRunResult? result, string stderr) = await ReadPlantedMutationReportAsync(
            repo, report => MakeFifo(report));

        Assert.Null(result);
        Assert.StartsWith("sy11a-test: could not read Stryker report at ", stderr, StringComparison.Ordinal);
        Assert.Contains("mutation-report.json is a FIFO, not a regular file", stderr, StringComparison.Ordinal);
    }

    // An honest Stryker report, one mutant of one file: the smallest
    // thing the reader parses, proving the link-safe reroute still
    // reads what pinned Stryker writes.
    private const string HonestMutationReport =
        """{"files":{"/repo/src/Prod/A.cs":{"source":"int a = 1;\n","mutants":[{"id":"1","mutatorName":"Arithmetic","replacement":"2","status":"Killed","location":{"start":{"line":1,"column":9},"end":{"line":1,"column":10}},"coveredBy":[]}]}}}""";

    [Fact]
    public async Task An_honest_mutation_report_still_reads_through_the_link_safe_shapeAsync()
    {
        using TempDirectory repo = new();

        (MutationRunResult? result, string stderr) = await ReadPlantedMutationReportAsync(
            repo, report => File.WriteAllText(report, HonestMutationReport));

        Assert.NotNull(result);
        Assert.Equal(string.Empty, stderr);
        MutantResult mutant = Assert.Single(result.Mutants);
        Assert.Equal("Killed", mutant.Status);
        Assert.Equal("1", mutant.OriginalText);
    }

    // A FIFO the way the sandbox leaves one: a named pipe of the host,
    // made through libc's mkfifo — the tier gate bans a process start
    // here (R-025), and /bin/sh is what the planted-run rows already run
    // through production. Off Linux, or on a libc without the export, the
    // row skips.
    private static void MakeFifo(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a FIFO is a Linux named pipe, made here with libc's mkfifo");
        try
        {
            Assert.Equal(0, UnsafeNativeMethods.MkFifo(path, 0644));
        }
        catch (DllNotFoundException ex)
        {
            Assert.Skip("mkfifo is not available here: " + ex.Message);
        }
        catch (EntryPointNotFoundException ex)
        {
            Assert.Skip("mkfifo is not available here: " + ex.Message);
        }
    }

    // CA1060 keeps every P/Invoke inside a holder named *NativeMethods; the
    // imports of the FIFO and the socket rows, in the shape of the production
    // one (RunResultFile's lstat).
    private static partial class UnsafeNativeMethods
    {
        [LibraryImport("libc", EntryPoint = "mkfifo", SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int MkFifo(string path, uint mode);

        [LibraryImport("libc", EntryPoint = "socket", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Socket(int domain, int type, int protocol);

        [LibraryImport("libc", EntryPoint = "bind", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Bind(int descriptor, [In] byte[] address, int addressLength);

        [LibraryImport("libc", EntryPoint = "close", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Close(int descriptor);
    }

    private static string FailedTrx(string testName) =>
        $"""<TestRun xmlns="{Ns}"><Results><UnitTestResult testName="{testName}" outcome="Failed" /></Results></TestRun>""";

    private static string PassedTrx(string testName) =>
        $"""<TestRun xmlns="{Ns}"><Results><UnitTestResult testName="{testName}" outcome="Passed" /></Results></TestRun>""";
}
