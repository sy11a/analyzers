using System.Xml.Linq;
using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.Tests;

/// <summary>
/// SY-POLICYVERSION: <c>sy11a-arch</c> and the <c>Sy11a.Analyzers</c> a project pins ship at one version (lockstep, maintainer 2026-10-14).
/// </summary>
public sealed class PolicyVersionCheckTests
{
    private static ToolProblem Mismatch(string expected, params (string Project, string Version)[] observed)
        => Assert.IsType<ToolProblem>(PolicyVersionCheck.Evaluate(expected, observed));

    [Fact]
    public void Evaluate_ProjectsAtTheExpectedVersionAreNoProblem()
    {
        ToolProblem? problem = PolicyVersionCheck.Evaluate("1.2.3", [("A", "1.2.3"), ("B", "1.2.3")]);

        Assert.Null(problem);
    }

    [Fact]
    public void Evaluate_NoProjectsAreNoProblem()
        => Assert.Null(PolicyVersionCheck.Evaluate("1.2.3", []));

    [Fact]
    public void Evaluate_MismatchingProjectsAreOneProblemNamingEachOfThemSortedWithItsVersion()
    {
        ToolProblem problem = Mismatch("1.2.3", ("Zed", "1.0.0"), ("Fine", "1.2.3"), ("Alpha", "2.0.0"));

        Assert.Equal("SY-POLICYVERSION", problem.Id);
        Assert.Equal(
            "Alpha uses Sy11a.Analyzers 2.0.0; Zed uses Sy11a.Analyzers 1.0.0; sy11a-arch is 1.2.3; use matching versions of Sy11a.Analyzers and sy11a-arch",
            problem.Message);
        Assert.DoesNotContain("Fine", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_AProjectWithoutAVersionIsSkipped()
    {
        Assert.Null(PolicyVersionCheck.Evaluate("1.2.3", [("NoPolicy", string.Empty), ("A", "1.2.3")]));

        ToolProblem problem = Mismatch("1.2.3", ("NoPolicy", string.Empty), ("Old", "1.0.0"));

        Assert.DoesNotContain("NoPolicy", problem.Message, StringComparison.Ordinal);
        Assert.Contains("Old uses Sy11a.Analyzers 1.0.0", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_TheVersionsAreComparedIgnoringCase()
        => Assert.Null(PolicyVersionCheck.Evaluate("1.2.3-RC1", [("A", "1.2.3-rc1")]));

    [Fact]
    public void Evaluate_AnEmptyExpectedVersionIsAProblemEvenWithoutProjects()
    {
        ToolProblem problem = Mismatch(string.Empty);

        Assert.Equal("SY-POLICYVERSION", problem.Id);
        Assert.Contains("no embedded Sy11aPackageVersion", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThisRepository_EveryProjectEvaluatesToNoVersionOrToTheVersionOfTheToolAsync()
    {
        string expected = EmbeddedPackageVersion.PackageVersion;
        Assert.NotEmpty(expected);
        string root = PackedTool.FindRepositoryRoot();
        string[] projects = [.. XDocument.Load(Path.Combine(root, "Sy11a.Analyzers.slnx"))
            .Descendants("Project")
            .Select(p => (string?)p.Attribute("Path"))
            .Where(path => path?.EndsWith(".csproj", StringComparison.Ordinal) is true)
            .Select(path => Path.Combine(root, path!)),];
        Assert.NotEmpty(projects);

        // The evaluations are independent read-only msbuild runs: they overlap, a few at a time, instead of queueing.
        CommandRun[] runs = new CommandRun[projects.Length];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, projects.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = TestContext.Current.CancellationToken },
            async (index, token) => runs[index] = await CommandRunner.RunAsync(
                "dotnet",
                ["msbuild", projects[index], "-nologo", "-nodeReuse:false", "-getProperty:Sy11aAnalyzersVersion"],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal),
                token));

        List<string> versions = [];
        for (int i = 0; i < projects.Length; i++)
        {
            Assert.True(runs[i].ExitCode is 0, projects[i] + Environment.NewLine + runs[i].Describe());
            string version = runs[i].Output.Trim();
            Assert.True(version.Length is 0 || string.Equals(version, expected, StringComparison.OrdinalIgnoreCase), $"{projects[i]} evaluates Sy11aAnalyzersVersion to '{version}', the tool is {expected}");
            versions.Add(version);
        }

        Assert.Contains(versions, version => version.Length > 0);
    }
}
