using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The report lists every other-configuration build once per project and configuration, in a stable order, with repository-relative paths.
/// </summary>
public sealed class RunOtherConfigurationTests
{
    private const string Root = "/work";
    private const string Lib = "/work/Lib/Lib.csproj";
    private const string Tool = "/work/Tool/Tool.csproj";
    private const string Target = "net10.0";
    private const string Release = "Release";
    private const string Staging = "Staging";

    private static BuildEvidence RecordOf(params BuildEvidenceOtherConfiguration[] rows) =>
        Record([], outerConfiguration: "Debug", otherConfigurations: rows);

    [Fact]
    public void From_DeduplicatesByPathAndConfigurationAcrossRecords()
    {
        BuildEvidence first = RecordOf(OtherConfiguration(Lib, Release, compiled: true, Target));
        BuildEvidence second = RecordOf(
            OtherConfiguration(Lib, Release, compiled: false, "net9.0"),
            OtherConfiguration(Lib, Staging, compiled: true, Target));

        IReadOnlyList<RunOtherConfiguration> rows = RunOtherConfiguration.From([first, second], Root);

        Assert.Equal(
            [
                new RunOtherConfiguration("Lib", "Lib/Lib.csproj", Release),
                new RunOtherConfiguration("Lib", "Lib/Lib.csproj", Staging),
            ],
            rows);
    }

    [Fact]
    public void From_SortsOrdinallyByPathThenConfiguration()
    {
        BuildEvidence record = RecordOf(
            OtherConfiguration(Tool, Release, compiled: true, Target),
            OtherConfiguration(Lib, Staging, compiled: true, Target),
            OtherConfiguration(Lib, Release, compiled: true, Target));

        IReadOnlyList<RunOtherConfiguration> rows = RunOtherConfiguration.From([record], Root);

        Assert.Equal(
            [("Lib/Lib.csproj", Release), ("Lib/Lib.csproj", Staging), ("Tool/Tool.csproj", Release)],
            [.. rows.Select(static r => (r.Path, r.Configuration))]);
    }

    [Fact]
    public void From_NamesTheProjectByItsFileNameWithoutTheExtension()
    {
        BuildEvidence record = RecordOf(OtherConfiguration(Tool, Release, compiled: false, Target));

        RunOtherConfiguration row = Assert.Single(RunOtherConfiguration.From([record], Root));

        Assert.Equal("Tool", row.Name);
        Assert.Equal("Tool/Tool.csproj", row.Path);
    }

    [Fact]
    public void From_RecordsWithoutOtherConfigurations_YieldNoRows()
    {
        Assert.Empty(RunOtherConfiguration.From([RecordOf()], Root));
        Assert.Empty(RunOtherConfiguration.From([], Root));
    }
}
