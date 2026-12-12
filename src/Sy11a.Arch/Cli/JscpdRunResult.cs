namespace Sy11a.Arch.Cli;

// The outcome of one jscpd invocation: success with the parsed JSON `Report`, or failure
// with a `FailureMessage` (the hint the brief asks for: asset URL, expected hash, cache
// path). `Report` is non-null on success and null on failure; `FailureMessage` is the
// opposite.
internal sealed record JscpdRunResult(bool Succeeded, JscpdReport? Report, string? FailureMessage)
{
    public static JscpdRunResult Ok(JscpdReport report)
        => new(Succeeded: true, Report: report, FailureMessage: null);

    public static JscpdRunResult Fail(string failureMessage)
        => new(Succeeded: false, Report: null, FailureMessage: failureMessage);
}