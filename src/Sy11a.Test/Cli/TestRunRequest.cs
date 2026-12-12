namespace Sy11a.Test.Cli;

// One test project's planned MTP run. TrxFileName is the name passed to
// `--report-xunit-trx-filename`: ProjectName + ".trx" for a first run,
// ProjectName + ".retry.trx" for the flaky retry (R-075). FilterMethods lists
// the retry's method keys, one `--filter-method` argument per key; it is empty
// for a first run. FilterClasses lists the classes of the vacuity run (#1120),
// one `--filter-class` argument per class; null or empty adds none. NoCoverage
// leaves out the coverlet arguments: the vacuity run reads no coverage.
// RunDirectory is the run root of the whole `sy11a-test check` run (#1128): the test
// process gets it as SY11A_TEST_RUN_DIR, so the test projects of one run can share
// one packed analyzer feed under it; null (a vacuity or direct run) exports nothing.
// ProgramTrustRoot is the root whose PATH entries the sandbox program's
// resolution skips besides RepositoryRoot: the vacuity run's tree is
// its RepositoryRoot, and the real checkout is its trust root (#1219); null
// means RepositoryRoot.
internal sealed record TestRunRequest(
    string DotnetPath,
    string TargetPath,
    string ResultsDirectory,
    string RepositoryRoot,
    string ProjectName,
    TestTierLimit Tier,
    string TrxFileName,
    IReadOnlyList<string> FilterMethods,
    IReadOnlyList<string>? FilterClasses = null,
    bool NoCoverage = false,
    string? RunDirectory = null,
    string? ProgramTrustRoot = null);
