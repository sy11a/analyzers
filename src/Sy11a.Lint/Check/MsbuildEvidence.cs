using Sy11a.Gate;
using Sy11a.Gate.MsbuildEvidence;

namespace Sy11a.Lint.Check;

// The adapter between the pipeline and the msbuild-evidence replay project
// (0006 step 2 T5, ruling 2026-10-18). `build.tool: msbuild` runs msbuild
// with `-bl:<runDir>/msbuild-<guid>.binlog` (BuildRunner) and stores the
// binlog path; the pipeline reads the record via this seam. The seam used
// to fail closed with SY-BUILDLOG; this round sends the binlog through the
// separate project (Sy11a.Gate.MsbuildEvidence) and writes the same
// `build-evidence.json` record the dotnet logger would have written.
// Producing the record via the same logger keeps every downstream step
// (BuildEvidenceReader, BuildClassifier, the SARIF cross-check, the
// compile-pin checks) byte-identical between build.tool: dotnet and
// build.tool: msbuild.
//
// This adapter still exposes the seam name (the BuildRunner comment, the
// BuildEvidenceReader.ProblemId detection in BuildRetry.AnyEvidenceProblem,
// the existing replay tests' assertions on ProblemId and the result record)
// and acts as a thin adapter to Sy11a.Gate.MsbuildEvidence.Replayer so the
// pipeline call site stays a single line. Signatures add the evidence record
// path, the trusted dotnet path and the pinned SDK version (from
// `dotnet --version` in the build's working directory, captured in
// TrustRoots.SdkVersion); the pipeline now passes all three.
internal static class MsbuildEvidence
{
    // The ToolProblem id used for every replay failure. Matches the
    // BuildEvidenceReader id so the pipeline's existing SY-BUILDLOG
    // detection in BuildRetry.AnyEvidenceProblem covers the replay's
    // failures without a second code path.
    public const string ProblemId = BuildEvidenceReader.ProblemId;

    // The single seam entry point. The pipeline calls this with the binlog
    // path the msbuild run produced (BuildRunner), the evidence record path
    // the pipeline will hand to BuildEvidenceReader, the trusted dotnet
    // path the SDK's MSBuild must lie under, the pinned SDK version the
    // locator must select (TrustRoots.SdkVersion; null when the trust roots
    // are not in scope), and the run's cancellation. On success, follows
    // the returned path (Success.EvidenceRecordPath) with BuildEvidenceReader.
    // On failure the pipeline folds Failure.Problem into the report's
    // problems list, so the run exits 2. `sdkVersion` precedes the
    // CancellationToken (CA1068) and is required so the pipeline must
    // explicitly thread the pinned version (or null) through; the
    // Replayer overload stays optional because the tests
    // call it without the version.
    public static async Task<MsbuildEvidenceResult> ReplayAsync(
        string binlogPath,
        string evidenceRecordPath,
        string trustedDotnetPath,
        string? sdkVersion,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(binlogPath);
        ArgumentException.ThrowIfNullOrEmpty(evidenceRecordPath);
        ArgumentException.ThrowIfNullOrEmpty(trustedDotnetPath);

        ReplayerOutcome outcome = await Replayer.ReplayAsync(
            binlogPath, evidenceRecordPath, trustedDotnetPath, cancellationToken, sdkVersion).ConfigureAwait(false);

        return FromOutcome(outcome);
    }

    // The replayer's outcome mapped onto the lint result. A success that
    // carries no evidence record path is a SY-BUILDLOG problem of its own
    // (fail closed) rather than a silent fallback to the unverified default
    // record path: the run cannot claim it verified what the build ran. The
    // mapping lives here, where the result is built, so every caller gets
    // the same fail-closed behaviour. internal so tests can call it without
    // a real replay.
    internal static MsbuildEvidenceResult FromOutcome(ReplayerOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        if (outcome.IsSuccess)
        {
            return string.IsNullOrEmpty(outcome.EvidenceRecordPath)
                ? MsbuildEvidenceResult.Failure(new ToolProblem(
                    ProblemId,
                    "the binlog replay reported success without an evidence record path; cannot verify what the build ran"))
                : MsbuildEvidenceResult.Success(outcome.EvidenceRecordPath);
        }

        return MsbuildEvidenceResult.Failure(outcome.Problem!);
    }

    // The result of one replay attempt. Success carries the evidence
    // record path (the file the existing BuildEvidenceReader reads);
    // Failure carries the ToolProblem the report's problems list
    // receives. Record types so the call site cannot mix them up.
    internal sealed record MsbuildEvidenceResult(bool IsSuccess, string? EvidenceRecordPath, ToolProblem? Problem)
    {
        public static MsbuildEvidenceResult Success(string evidenceRecordPath)
            => new(IsSuccess: true, EvidenceRecordPath: evidenceRecordPath, Problem: null);

        public static MsbuildEvidenceResult Failure(ToolProblem problem)
            => new(IsSuccess: false, EvidenceRecordPath: null, Problem: problem);
    }
}
