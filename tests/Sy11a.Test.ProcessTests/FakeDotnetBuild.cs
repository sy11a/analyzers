using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Arch.Tests;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// The fixture of the build-step rows (BuildSelectionRunProcessTests, BuildStepIsolationProcessTests): a repository with a
/// stand-in for <c>dotnet</c> that logs the arguments of every invocation and plants the evidence record the build logger
/// would have written at the record path it was handed (#1184). Since #1369 S4-2b every step runs in the gate's tool load
/// sandbox under the fixture's own sandbox decision (TestSandboxDecision over the repository, disposed with the fixture): the
/// script, its call log and its plants sit in the repository (the script's folder is bound read-only as the trusted dotnet's,
/// the repository writable), the run's temp root lies outside it and is bound by no sandbox (F4), and the record path the
/// script is handed is <c>&lt;run&gt;/build/evidence-NNN.json</c> of the step's own run directory (<c>sy11a-test-build-*</c>),
/// which the host copies back into the temp root's build folder after the step. A build skips on a host without a trusted,
/// working bwrap, setpriv, unshare and pasta (RestoreSandboxHost).
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class FakeDotnetBuild : IDisposable
{
    public const string PlainProject = "<Project Sdk=\"Microsoft.NET.Sdk\" />";

    private const string EntryName = "Sy.slnx";

    private readonly TempDirectory _dir = new();

    private readonly string _log;

    public FakeDotnetBuild()
    {
        _ = Directory.CreateDirectory(Repository);
        Sandbox = new TestSandboxDecision(Repository);
        _log = Path.Combine(Repository, "calls.log");
        Script = Path.Combine(Repository, "fake-sdk", "dotnet");
        // Beside the log and the record plants: `fail-<record>` (the exit code), `rec-<record>` (the record to write),
        // `forge-<record>` (a record copied to the temp root's path of the NEXT step's record, its outcome logged to
        // forge.log) and `linger-<record>` (the duration of a `setsid sleep` left running after the step exits).
        const string Template = """
            #!/bin/sh
            echo "$*" >> 'LOG'
            for last; do :; done
            rec="${last##*;}"
            name="${rec##*/}"
            if [ -f 'PLANTS'/forge-"$name" ]; then
              if cp 'PLANTS'/forge-"$name" 'FORGED' 2>/dev/null; then echo copied; else echo refused; fi >> 'PLANTS'/forge.log
            fi
            if [ -f 'PLANTS'/linger-"$name" ]; then setsid sleep "$(cat 'PLANTS'/linger-"$name")" </dev/null >/dev/null 2>&1 & fi
            if [ -f 'PLANTS'/fail-"$name" ]; then exit "$(cat 'PLANTS'/fail-"$name")"; fi
            if [ -f 'PLANTS'/rec-"$name" ]; then cp 'PLANTS'/rec-"$name" "$rec"; fi
            exit 0

            """;
        _ = InProcessRun.WriteExecutable(
            Script,
            Template.Replace("LOG", _log, StringComparison.Ordinal).Replace("PLANTS", Plants, StringComparison.Ordinal).Replace("FORGED", RecordPath(2), StringComparison.Ordinal));
        _ = Directory.CreateDirectory(Plants);
    }

    public TestSandboxDecision Sandbox { get; }

    public string Script { get; }

    public string Root => _dir.Path;

    public string Repository => _dir.Combine("repo");

    public string Plants => Path.Combine(Repository, "plants");

    // Outside the repository: no sandbox binds it.
    public string TempRoot => _dir.Combine("temp");

    public string EntryTarget => Path.Combine(Repository, EntryName);

    public string[] Calls => File.Exists(_log) ? File.ReadAllLines(_log) : [];

    public void Dispose()
    {
        Sandbox.Dispose();
        _dir.Dispose();
    }

    public string ProjectPath(string name) => Path.Combine(Repository, "src", name, name + ".csproj");

    public static string RecordName(int number) => "evidence-" + number.ToString("D3", CultureInfo.InvariantCulture) + ".json";

    // The temp root's path of the record of step `number`, where the host reads it after the copy-back.
    public string RecordPath(int number) => Path.Combine(TempRoot, "build", RecordName(number));

    // An evidence record with one Csc per project of `compiledProjects`.
    public static BuildEvidence RecordOf(params string[] compiledProjects)
    {
        List<BuildEvidenceProject> projects = [];
        foreach (string project in compiledProjects)
        {
            BuildEvidenceTask csc = new("Csc", "CoreCompile", string.Empty, CommandLine: null, []);
            projects.Add(new BuildEvidenceProject(project, "net10.0", new Dictionary<string, string>(StringComparer.Ordinal), [], [csc], [new BuildEvidenceImport("/sdk/Microsoft.CSharp.targets", string.Empty, 0, 0)]));
        }

        return new BuildEvidence(
            BuildEvidence.CurrentSchemaVersion, Succeeded: true, OuterConfiguration: "Debug", projects, [], [], [], SkippedImports: []);
    }

    public void Plant(string kind, int number, string content) => File.WriteAllText(Path.Combine(Plants, kind + "-" + RecordName(number)), content);

    public void PlantRecord(int number, params string[] compiledProjects)
        => Plant("rec", number, JsonSerializer.Serialize(RecordOf(compiledProjects), BuildEvidence.SerializerOptions));

    public void PlantFailure(int number, int exitCode) => Plant("fail", number, exitCode.ToString(CultureInfo.InvariantCulture));

    // The build step under the fixture's sandbox decision, after the skip of a host without the sandbox: the result (no
    // sandbox refusal) and the calls the stand-in logged.
    public async Task<(BuildSelectionResult Result, string[] Calls)> BuildAsync(List<string>? perProjectTargets, ForcedCscSet? forced)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(Repository);
        BuildSelectionResult result = await BuildSelection.RunAsync(
            EntryTarget, perProjectTargets, TempRoot, Repository, Sandbox, Script, Repository, TestContext.Current.CancellationToken, forced);
        Assert.True(result.SandboxRefusal is null, result.SandboxRefusal);
        return (result, Calls);
    }

    // A result the run stopped on its records: no failed build, one SY-BUILDLOG problem and an empty index; the problem's
    // message.
    public static string SingleBuildLogProblem(BuildSelectionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Assert.Null(result.FailedBuild);
        Assert.Empty(result.Evidence.Entries);
        ToolProblem problem = Assert.Single(result.EvidenceProblems);
        Assert.Equal(BuildEvidenceReader.ProblemId, problem.Id, StringComparer.Ordinal);
        return problem.Message;
    }

    // The forced set of `changedProjects` (their project files written, each with one changed source).
    public ForcedCscSet ForcedSetOf(params string[] changedProjects)
    {
        List<string> files = [];
        List<string> headProjects = [];
        foreach (string name in changedProjects)
        {
            File.WriteAllText(CreatedProject(name), PlainProject);
            files.Add($"src/{name}/Code.cs");
            headProjects.Add($"src/{name}/{name}.csproj");
        }

        string[] absolute = [.. changedProjects.Select(name => ProjectPath(name))];
        return ForcedCscSet.Compute(InputsOf(files, headProjects, absolute), [], Repository);
    }

    // The project file path of `name`, its folder created.
    public string CreatedProject(string name)
    {
        string project = ProjectPath(name);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(project)!);
        return project;
    }

    public static AffectedRunInputs InputsOf(List<string> changedFiles, List<string> headProjects, string[] production)
    {
        ChangedLines changed = new(changedFiles.ToDictionary(static p => p, static _ => new ChangedFileLines(WholeFile: true, []), StringComparer.Ordinal), NoRepositoryRoot.Value);
        TestChangeAnalysis changes = new([], new HashSet<string>(StringComparer.Ordinal), changed, [.. headProjects]);
        return new AffectedRunInputs(
            changes, [], new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(production, StringComparer.Ordinal), new HashSet<string>(production, StringComparer.Ordinal));
    }
}
