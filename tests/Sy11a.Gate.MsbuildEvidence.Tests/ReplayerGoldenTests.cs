using System.Diagnostics;
using System.Text.Json.Nodes;
using Sy11a.Lint.Tests;

namespace Sy11a.Gate.MsbuildEvidence.Tests;

// The golden test (spec 0006, replay condition 3): ONE `dotnet build` of a tiny project
// runs the live Sy11aBuildLogger (-logger:, as build.tool: dotnet does) and writes a
// binlog (-bl:, as build.tool: msbuild does) from the same inputs; the binlog is
// replayed into a second record, and the two records must be equal.
public sealed class ReplayerGoldenTests
{
    private const string FixtureProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <OutputType>Library</OutputType>
            <ImplicitUsings>disable</ImplicitUsings>
            <Nullable>enable</Nullable>
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
          </PropertyGroup>
        </Project>
        """;

    private const string FixtureSource = """
        namespace Golden;

        public static class Greeter
        {
            public static string Greet(string name) => "hello " + name;
        }
        """;

    [Fact]
    public async Task ReplayedBinlog_ProducesTheSameRecordAsTheLiveLoggerAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using TempDirectory dir = new();
        string projectDir = dir.Combine("proj");
        _ = Directory.CreateDirectory(projectDir);
        string project = Path.Combine(projectDir, "Golden.csproj");
        await File.WriteAllTextAsync(project, FixtureProject, ct);
        await File.WriteAllTextAsync(Path.Combine(projectDir, "Greeter.cs"), FixtureSource, ct);

        string liveRecord = dir.Combine("live", "build-evidence.json");
        string replayRecord = dir.Combine("replay", "build-evidence.json");
        string binlog = dir.Combine("run", "golden.binlog");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(liveRecord)!);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(replayRecord)!);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(binlog)!);

        string trustedDotnet = TrustedDotnet.Resolve();
        int exit = await BuildAsync(trustedDotnet, project, binlog, liveRecord, ct);
        Assert.Equal(0, exit);
        Assert.True(File.Exists(binlog), "the build wrote no binlog");
        Assert.True(File.Exists(liveRecord), "the live logger wrote no record");

        ReplayerOutcome outcome = await Replayer.ReplayAsync(binlog, replayRecord, trustedDotnet, ct);

        Assert.True(outcome.IsSuccess, outcome.Problem?.Message);
        Assert.Equal(replayRecord, outcome.EvidenceRecordPath);
        Assert.True(File.Exists(replayRecord));

        string live = Normalise(await File.ReadAllTextAsync(liveRecord, ct), projectDir);
        string replay = Normalise(await File.ReadAllTextAsync(replayRecord, ct), projectDir);
        Assert.Equal(live, replay);

        // The comparison is not vacuous: the record names the fixture project and its compiler run.
        Assert.Contains("Golden.csproj", live, StringComparison.Ordinal);
        Assert.Contains("\"succeeded\":true", live, StringComparison.Ordinal);
        Assert.Contains("Greeter.cs", live, StringComparison.Ordinal);
    }

    // Normalisation. The two records come from the same build, so almost everything is
    // identical. What may legitimately differ:
    //   - absolute paths: the scratch directory is random per run, so it is replaced with a
    //     token (the same scratch directory is in both records, but the token keeps the
    //     comparison stable and readable in a failure);
    //   - the JSON is re-serialised through JsonNode so formatting cannot matter.
    // Nothing else is normalised: if a timestamp, id or order difference shows up, the
    // replay is not equal to the live logger and the test must say so.
    private static string Normalise(string json, string projectDir)
    {
        string root = Path.GetDirectoryName(projectDir)!;
        JsonNode node = JsonNode.Parse(json)!;
        return node.ToJsonString().Replace(root, "<SCRATCH>", StringComparison.Ordinal);
    }

    private static async Task<int> BuildAsync(
        string dotnet, string project, string binlog, string record, CancellationToken ct)
    {
        string loggerDll = Path.Combine(AppContext.BaseDirectory, "Sy11a.Gate.BuildLogger.dll");
        Assert.True(File.Exists(loggerDll), $"the logger dll is missing at {loggerDll}");

        ProcessStartInfo startInfo = ChildProcess.BinlogBuildStartInfo(
            dotnet, project, binlog, ["-logger:Sy11a.Gate.BuildLogger.Sy11aBuildLogger," + loggerDll + ";" + record]);
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(
            startInfo, "dotnet " + string.Join(' ', startInfo.ArgumentList), TierTimeout.CommandBound, ct);
        Assert.True(exitCode is 0, output + error);
        return exitCode;
    }
}
