using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// Maps one test project's run outcome to gate findings and tool problems:
// - exit 0: nothing;
// - exit 2: one SYT-FAIL per failed UnitTestResult of the TRX (first line of the
//   ErrorInfo message), else one SYT-FAIL for the project with the output tail;
//   a failed test that passed on the single flaky retry (R-075) instead gives one
//   SYT-FLAKY, at level error when the change touched the test (IsTouched: exact
//   method key, the same method name for an inherited test, or an unknown key)
//   and note otherwise, including every flaky test in full mode;
// - exit 8: SYT-NOTESTS (R-072);
// - exit 3 or hard-killed: SYT-TIMEOUT with the tests MTP reported as still running
//   (R-074); except an exit 3 that is a native-runner argument abort (see
//   IsArgumentAbort), which is the tool problem SYT-RUN (#1181);
// - anything else: tool problem SYT-RUN with the exit code and the output tail.
// The retry run never maps to a finding or a tool problem of its own: its outcome
// only turns the first run's SYT-FAIL into SYT-FLAKY.
internal static class TestRunOutcomeMapper
{
    public static void Map(
        TestProject project,
        TestRunResult run,
        IReadOnlyList<TrxTestResult>? trxResults,
        TestRunResult? retryRun,
        IReadOnlyList<TrxTestResult>? retryTrxResults,
        IReadOnlySet<string>? touchedTestKeys,
        List<Finding> findings,
        List<ToolProblem> problems)
    {
        // HardKilled first: the exit code of a killed process is not meaningful.
        if (!run.HardKilled && IsArgumentAbort(run))
        {
            problems.Add(new ToolProblem(
                "SYT-RUN",
                $"{project.Name} exited with code 3 before running tests (the host rejected its arguments, not a timeout). Output tail:{Environment.NewLine}{OutputTail.Tail(run.Output, 20)}"));
            return;
        }

        if (run.HardKilled || run.ExitCode is 3)
        {
            string names = StillRunningNames(run.Output);
            string minutes = project.Tier.Minutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
            findings.Add(MakeFinding(project, "SYT-TIMEOUT", $"{project.Name} exceeded the {project.Tier.Tier} limit of {minutes} min; still running: {names}", "error"));
            return;
        }

        if (run.ExitCode is 0)
        {
            return;
        }

        if (run.ExitCode is 2)
        {
            MapFailures(project, run, trxResults, retryRun, retryTrxResults, touchedTestKeys, findings);
            return;
        }

        if (run.ExitCode is 8)
        {
            findings.Add(MakeFinding(project, "SYT-NOTESTS", $"zero tests ran in {project.Name}", "error"));
            return;
        }

        string exitCode = run.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        problems.Add(new ToolProblem(
            "SYT-RUN",
            $"{project.Name} exited with code {exitCode}. Output tail:{Environment.NewLine}{OutputTail.Tail(run.Output, 20)}"));
    }

    // Exit 3 is also what the native xunit.v3 runner returns when it rejects the MTP
    // arguments ("unknown option: --results-directory"): a dual-entry-point host
    // started under --no-build after a plain build (#1181). That is a tool problem,
    // not a timeout. The narrowest reliable signal is the host's own rejection text
    // together with the absence of MTP's "still running after" lines: a real MTP
    // timeout always prints those lines for the tests it cancels and never prints an
    // option rejection, and an exit 3 with neither (empty output) keeps the timeout
    // mapping, because the exit code alone has always meant a timeout.
    private static bool IsArgumentAbort(TestRunResult run)
    {
        return run.ExitCode is 3
            && !run.Output.Contains("still running after", StringComparison.Ordinal)
            && run.Output.Contains("unknown option", StringComparison.OrdinalIgnoreCase);
    }

    private static void MapFailures(
        TestProject project,
        TestRunResult run,
        IReadOnlyList<TrxTestResult>? trxResults,
        TestRunResult? retryRun,
        IReadOnlyList<TrxTestResult>? retryTrxResults,
        IReadOnlySet<string>? touchedTestKeys,
        List<Finding> findings)
    {
        List<TrxTestResult> failed = [.. (trxResults ?? []).Where(r => r.Outcome.Equals("Failed", StringComparison.OrdinalIgnoreCase))];
        if (failed.Count is 0)
        {
            findings.Add(MakeFinding(project, "SYT-FAIL", $"{project.Name} failed. Output tail:{Environment.NewLine}{OutputTail.Tail(run.Output, 20)}", "error"));
            return;
        }

        foreach (TrxTestResult test in failed)
        {
            if (PassedOnRetry(test.TestName, retryRun, retryTrxResults))
            {
                bool touched = IsTouched(test.MethodKey, touchedTestKeys);
                findings.Add(MakeFinding(
                    project,
                    "SYT-FLAKY",
                    $"{test.TestName} failed, then passed on the retry: {FirstLine(test.Message)}",
                    touched ? "error" : "note"));
            }
            else
            {
                findings.Add(MakeFinding(project, "SYT-FAIL", $"{test.TestName} failed: {FirstLine(test.Message)}", "error"));
            }
        }
    }

    // Decides whether a flaky failed test counts as touched by the change, and so
    // maps to SYT-FLAKY at level error instead of note. Null touched keys (full
    // mode) never count as touched: full mode stays note for every flaky test. An
    // unknown method key (the TRX carries no key) counts as touched. Exact
    // ordinal key match; else any touched key with the same method name (the
    // text after the last '.' of both keys, ordinal): TestMethodIndex keys a
    // [Fact] by the class that declares it while the TRX reports the concrete
    // class that ran it, so an inherited test never matches exactly. That name
    // match can flag an untouched flaky test as touched when a touched test
    // elsewhere has the same method name; that is intended, the gate errs strict.
    internal static bool IsTouched(string? methodKey, IReadOnlySet<string>? touchedTestKeys)
    {
        if (touchedTestKeys is null)
        {
            return false;
        }

        if (methodKey is null)
        {
            return true;
        }

        if (touchedTestKeys.Contains(methodKey))
        {
            return true;
        }

        string methodName = MethodNameOf(methodKey);
        foreach (string touched in touchedTestKeys)
        {
            if (MethodNameOf(touched).Equals(methodName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string MethodNameOf(string key)
    {
        int lastDot = key.LastIndexOf('.', StringComparison.Ordinal);
        return lastDot < 0 ? key : key[(lastDot + 1)..];
    }

    // A failed first-run result is flaky when the retry ran to an outcome (exit 0
    // or 2, not hard-killed) and its TRX reports the same test as Passed. Every
    // other retry outcome (timed out, hard-killed, exit 8 or anything else, no
    // TRX, or the test failing again or missing) leaves the result SYT-FAIL.
    private static bool PassedOnRetry(string testName, TestRunResult? retryRun, IReadOnlyList<TrxTestResult>? retryTrxResults)
    {
        if (retryRun is not { HardKilled: false, ExitCode: 0 or 2 })
        {
            return false;
        }

        foreach (TrxTestResult retry in retryTrxResults ?? [])
        {
            if (retry.TestName.Equals(testName, StringComparison.Ordinal)
                && retry.Outcome.Equals("Passed", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static Finding MakeFinding(TestProject project, string ruleId, string message, string level)
    {
        return new Finding(
            ruleId,
            level,
            message,
            project.RepoRelativePath,
            1,
            1,
            1,
            1,
            [project.Name],
            []);
    }

    // MTP prints `[slow] still running after 1m 00s: Tests.Sleep` while cancelling;
    // the name is the text after the first ": " that follows the marker (theory
    // names can contain ": " themselves). Names are de-duplicated, first seen first.
    private static string StillRunningNames(string output)
    {
        List<string> names = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string rawLine in output.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            int marker = line.IndexOf("still running after", StringComparison.Ordinal);
            if (marker < 0)
            {
                continue;
            }

            int separator = line.IndexOf(": ", marker, StringComparison.Ordinal);
            if (separator >= 0 && separator + 2 < line.Length)
            {
                string name = line[(separator + 2)..];
                if (seen.Add(name))
                {
                    names.Add(name);
                }
            }
        }

        return names.Count > 0 ? string.Join("; ", names) : "unknown";
    }

    private static string FirstLine(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "(no message)";
        }

        string first = message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')[0].Trim();
        return first.Length > 0 ? first : "(no message)";
    }
}
