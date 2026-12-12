using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli.Profile;

// The result of the shared profile-build step (case 0006 step 3): either
// Built - the working-tree change, the pipeline's report and the evidence /
// inject pair the caller finalises into its report (for `check` the
// `ProfileReportFinalizer` inputs) - or Exit, the exit code after the step
// already wrote its error report. Avoids the out-parameter rule on async
// methods, the same way ProfileBuild's PolicyOrExit does.
//
// 0006 step 4 plan item 16 (report severities): ProfileSeverities is the
// profile's id -> lower-case severity map forwarded from
// PolicyOrExit.Ready; null when gate.json names no profile - the report
// reads the main / test-project / bulk layers as it does today.
internal abstract record ProfileBuildOutcome
{
    private ProfileBuildOutcome() { }

    internal sealed record Built(
        WorkingTreeChange Change,
        CheckReport Report,
        Sy11a.Gate.BuildEvidence? Evidence,
        InjectPolicy? Inject,
        IReadOnlyDictionary<string, string>? ProfileSeverities = null) : ProfileBuildOutcome;

    internal sealed record Exit(int ExitCode) : ProfileBuildOutcome;
}
