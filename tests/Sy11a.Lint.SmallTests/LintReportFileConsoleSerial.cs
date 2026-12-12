namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The console is process wide: the report-file tests redirect it, so they share this collection and never run at the same time.
/// </summary>
[CollectionDefinition(LintReportFileTests.ConsoleName, DisableParallelization = true)]
public sealed class LintReportFileConsoleSerial;
