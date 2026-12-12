namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// One prepared run of the real sy11a-test process: where it runs, its arguments, its environment and the report file it
/// was told to write (or writes by default). <see cref="GateToolHarness.RunAsync"/> runs it.
/// </summary>
internal sealed record GateRun(
    string WorkingDirectory,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    string ReportPath);
