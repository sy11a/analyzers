using System.Text.Json;
using Sy11a.Gate;
using static Sy11a.Lint.EndToEndTests.CheckRepo;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

// #1374: the sandboxed restore runs the repository's targets with the run directory writable, and that directory is the
// build's own: the logger writes `build-evidence.json` there and the compiler its `<guid>.sarif` files. A restore target
// plants a well-formed record and a SARIF there. The stage clears the directory after the restore and before the build, so
// the plant never reaches the build or the evidence reader: a plant the clear cannot remove (the restore took the write bit
// away) is the run's SY-SANDBOX problem naming the directory, exit 2, and no build; a plant left writable is removed, and
// the run is the fixture's own outcome (the plant's targets are its only findings). Linux with a working bwrap, like the other sandbox rows.
public sealed class CheckRestorePlantEndToEndTests : IDisposable
{
    // The restore hook: copies the plant into the run directory (the restore gets it as Sy11aLintRunDir, the same -p: switch
    // the build gets) and adds the extra markup of the row. `plant-ran.txt` holds the run directory and shows the hook ran,
    // so the row is not vacuous.
    private static string PlantTargets(string extra)
    {
        return $"""
            <Project>
              <Target Name="PlantTheBuildEvidence" AfterTargets="Restore" Condition="'$(Sy11aLintRunDir)' != ''">
                <ItemGroup>
                  <_Sy11aPlant Include="$(MSBuildProjectDirectory)/../plant/*" />
                </ItemGroup>
                <Copy SourceFiles="@(_Sy11aPlant)" DestinationFolder="$(Sy11aLintRunDir)" />
                {extra}
                <WriteLinesToFile File="$(MSBuildProjectDirectory)/plant-ran.txt" Lines="$(Sy11aLintRunDir)" Overwrite="true" />
              </Target>
            </Project>
            """;
    }

    // Creates the build's http-cache directory the host would otherwise create there, and makes the directory read-only,
    // so the clear cannot remove the plant (and, without the clear, the build's logger could not replace it).
    private const string ReadOnlyPlant = """
        <MakeDir Directories="$(Sy11aLintRunDir)/nuget-http-cache" />
            <Exec Command="chmod a-w &quot;$(Sy11aLintRunDir)&quot;" />
        """;

    // A directory where the logger's record goes (the copied record file makes way for it): a logger that found it there
    // could not move its record into place.
    private const string RecordNameTakenPlant = """
        <Delete Files="$(Sy11aLintRunDir)/build-evidence.json" />
            <MakeDir Directories="$(Sy11aLintRunDir)/build-evidence.json/taken" />
        """;

    // The rule id of the planted SARIF's error result: it must never show up in the run's report.
    private const string PlantedRuleId = "SYPLANT1374";

    private const string CleanSarif = """
        {
          "$schema": "https://json.schemastore.org/sarif-2.1.0.json",
          "version": "2.1.0",
          "runs": [
            {
              "tool": { "driver": { "name": "Microsoft (R) Visual C# Compiler", "version": "5.0.0.0", "rules": [] } },
              "results": []
            }
          ]
        }
        """;

    // A SARIF with one error result of a rule no analyzer has: read as the build's own, it would be a finding.
    private const string FindingSarif = $$"""
        {
          "$schema": "https://json.schemastore.org/sarif-2.1.0.json",
          "version": "2.1.0",
          "runs": [
            {
              "tool": { "driver": { "name": "Microsoft (R) Visual C# Compiler", "version": "5.0.0.0", "rules": [{ "id": "{{PlantedRuleId}}" }] } },
              "results": [
                {
                  "ruleId": "{{PlantedRuleId}}",
                  "level": "error",
                  "message": { "text": "planted by the restore" },
                  "locations": [{ "physicalLocation": { "artifactLocation": { "uri": "Program.cs" }, "region": { "startLine": 1, "startColumn": 1 } } }]
                }
              ]
            }
          ]
        }
        """;

    private readonly CheckRepo _repo;

    private readonly string _lintTemp;

    public CheckRestorePlantEndToEndTests(PackedPolicy policy)
    {
        _repo = new CheckRepo(policy);
        _lintTemp = Directory.CreateDirectory(Path.Combine(_repo.Wrapper, "lint-tmp")).FullName;
    }

    // The plant leaves the run directory read-only, so the tool cannot remove it; the write bits come back before the
    // repository is deleted.
    public void Dispose()
    {
        if (!OperatingSystem.IsLinux())
        {
            _repo.Dispose();
            return;
        }

        foreach (string directory in Directory.EnumerateDirectories(_lintTemp, "*", SearchOption.AllDirectories).Prepend(_lintTemp))
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _repo.Dispose();
    }

    private static void RequireLinuxSandbox() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only (sandbox: none (platform) elsewhere)");

    // The small rows' probe: a file created in a directory without write bits means the process ignores them, and the
    // read-only plant would be cleared like a writable one. The probe directory gets its write bits back in Dispose.
    private bool WriteBitsAreIgnored()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        string directory = Directory.CreateDirectory(Path.Combine(_lintTemp, "write-bit-probe")).FullName;
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        string probe = Path.Combine(directory, "probe");
        try
        {
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // A record the reader accepts (the current schema, no logger errors, a successful build) and a SARIF: the plant a
    // restore target would leave to turn a failed logger into a clean run, or to add a finding the build never made.
    private void WritePlant(string sarif)
    {
        BuildEvidence planted = new(
            SchemaVersion: BuildEvidence.CurrentSchemaVersion,
            Succeeded: true,
            OuterConfiguration: "Debug",
            Projects: [],
            OtherConfigurations: [],
            Diagnostics: [],
            LoggerErrors: [],
            SkippedImports: []);
        _repo.WriteFile("plant/build-evidence.json", JsonSerializer.Serialize(planted, BuildEvidence.SerializerOptions));
        _repo.WriteFile("plant/" + Guid.NewGuid().ToString("D") + ".sarif", sarif);
    }

    private async Task<(ToolRun Run, string RunDirectory)> CheckWithPlantAsync(string extra, string sarif)
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Directory.Build.targets", PlantTargets(extra));
        WritePlant(sarif);
        Dictionary<string, string> environment = new(_repo.Policy.Environment, StringComparer.Ordinal) { ["TMPDIR"] = _lintTemp };

        ToolRun run = await _repo.CheckCopiedAsync("Clean", environment);

        string plantRan = Path.Combine(_repo.Root, "Clean", "plant-ran.txt");
        Assert.True(File.Exists(plantRan), "the restore's plant never ran, so the row proves nothing." + Environment.NewLine + run.Describe());
        Assert.Contains("sandbox: bwrap", run.Stdout.Split('\n', StringSplitOptions.TrimEntries), StringComparer.Ordinal);
        return (run, (await File.ReadAllTextAsync(plantRan, TestContext.Current.CancellationToken)).Trim());
    }

    // The plant the clear cannot remove: the run stops before the build with SY-SANDBOX naming the run directory - never a
    // build that would read the plant, never exit 0.
    [Fact]
    public async Task ARecordAndSarifPlantedByTheRestore_InAReadOnlyRunDirectory_IsASandboxErrorAndNoBuildAsync()
    {
        RequireLinuxSandbox();
        Assert.SkipWhen(WriteBitsAreIgnored(), "the process ignores write bits (root or CAP_DAC_OVERRIDE), so the plant stays deletable");

        (ToolRun run, string runDirectory) = await CheckWithPlantAsync(ReadOnlyPlant, CleanSarif);

        run.AssertExit(2);
        Assert.Equal("error", Property(run.Sarif, "sy11a.status"));
        Assert.DoesNotContain("SY-BUILD", NotificationIds(run), StringComparer.Ordinal);
        string text = NotificationText(run, "SY-SANDBOX");
        Assert.Contains("the run directory " + runDirectory + " could not be cleared before the build", text, StringComparison.Ordinal);
        Assert.Contains("#1374", text, StringComparison.Ordinal);
        Assert.DoesNotContain("retrying after", run.Stderr, StringComparison.Ordinal);
    }

    // The plant left writable: the clear removes it, the build's own record and SARIF are the evidence, and the run is the
    // fixture's own outcome at the first attempt - the planted finding never shows up.
    [Fact]
    public async Task ARecordAndSarifPlantedByTheRestore_InAWritableRunDirectory_AreNeverReadAsync()
    {
        RequireLinuxSandbox();

        (ToolRun run, _) = await CheckWithPlantAsync(string.Empty, FindingSarif);

        AssertTheBuildsOwnOutcome(run);
        Assert.Empty(ResultsOf(run, PlantedRuleId));
        Assert.DoesNotContain(PlantedRuleId, run.Sarif.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(PlantedRuleId, run.Stdout, StringComparison.Ordinal);
    }

    // A directory planted where the logger's record goes: the clear removes it, so the first build's logger writes its
    // record - no failed logger, no retry.
    [Fact]
    public async Task ADirectoryPlantedAtTheRecordsName_IsClearedAndTheFirstBuildWritesItsRecordAsync()
    {
        RequireLinuxSandbox();

        (ToolRun run, _) = await CheckWithPlantAsync(RecordNameTakenPlant, CleanSarif);

        AssertTheBuildsOwnOutcome(run);
    }

    // The Clean fixture with the plant's targets: the build succeeds, and its only findings are the gate's SY-BUILDPROP rows
    // on the plant's own use of the run directory's gate token - exit 1, no tool problem, no retry.
    private static void AssertTheBuildsOwnOutcome(ToolRun run)
    {
        run.AssertExit(1);
        Assert.Equal("findings", Property(run.Sarif, "sy11a.status"));
        Assert.All(Results(run.Sarif), r =>
        {
            Assert.Equal("SY-BUILDPROP", (string?)r["ruleId"]);
            Assert.Contains("Sy11aLintRunDir is a gate token", (string?)r["message"]!["text"] ?? string.Empty, StringComparison.Ordinal);
        });
        Assert.NotEmpty(Results(run.Sarif));
        Assert.DoesNotContain("SY-BUILD", NotificationIds(run), StringComparer.Ordinal);
        Assert.DoesNotContain("SY-SANDBOX", NotificationIds(run), StringComparer.Ordinal);
        Assert.DoesNotContain("retrying after", run.Stderr, StringComparison.Ordinal);
    }
}
