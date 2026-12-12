using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The shared harness of the #867 trust-path tests and the #963 build-directory tests: it records one
/// project in the build logger's evidence and hands that record to the lint's evidence build, so both
/// test classes drive the lint the same way.
/// </summary>
internal static class BuildEvidenceHarness
{
    /// <summary>
    /// Records one project at <paramref name="projectPath"/> whose evaluated project directory is
    /// <paramref name="projectDirectory"/> and returns the one project the lint built from that record.
    /// <paramref name="liveLogger"/> says the record came from the live build logger (gate mode: the
    /// recorded answers decide) or from a replayed binlog (msbuild mode: the lint probes the disk).
    /// </summary>
    public static CompiledProject Single(
        string projectPath,
        string projectDirectory,
        BuildEvidenceTaskParameter[] inputs,
        bool liveLogger,
        IReadOnlyDictionary<string, bool>? agreement = null,
        IReadOnlyDictionary<string, string>? hashes = null,
        (string Name, string Value)[]? more = null,
        bool? binPathAgrees = null)
    {
        Dictionary<string, string> properties = new(StringComparer.Ordinal) { ["MSBuildProjectDirectory"] = projectDirectory };
        (string Name, string Value)[] extra = more ?? [];
        foreach ((string name, string value) in extra)
        {
            properties[name] = value;
        }

        BuildEvidenceTask csc = Csc("/sdk/Roslyn/Microsoft.Build.Tasks.CodeAnalysis.dll", "/sdk/Roslyn/bincore/csc", inputs) with
        {
            InputFileHashes = hashes,
            TrustPathAgreement = agreement,
        };
        BuildEvidenceProject entry = Project(projectPath, "net10.0", [csc], properties) with { MsBuildBinPathAgrees = binPathAgrees };
        List<ToolProblem> problems = [];
        IReadOnlyList<CompiledProject> projects = BuildEvidenceProjects.Build(Record([entry]), problems, liveLogger);
        Assert.Empty(problems);
        return Assert.Single(projects);
    }
}
