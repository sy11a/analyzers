namespace Sy11a.Test.Cli;

// One <UnitTestResult> of a TRX report. MethodKey is the "className.name" of the
// test's <TestMethod>, the same key form as TestMethodIndex (nested classes
// joined with '+', theory rows sharing one key). It is null when the TRX does
// not carry it: no testId, no matching <UnitTest>, no <TestMethod>, or an empty
// class or method name. Duration is parsed from the <UnitTestResult> "duration"
// attribute (hh:mm:ss.fffffff); null when the attribute is missing or the
// TimeSpan.TryParse fails, so the slowest-tests report (R-087) skips the row.
internal sealed record TrxTestResult(string TestName, string Outcome, string? Message, string? MethodKey)
{
    public TimeSpan? Duration { get; init; }
}
