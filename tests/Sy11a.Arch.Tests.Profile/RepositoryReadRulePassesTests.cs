using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Arch.Cli;
using Sy11a.Arch.Cli.Load.Child;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Tests;

/// <summary>
/// SYA1004 (#1233) through <c>RulePasses.Run</c>, the entry the run calls, in this process with the real <c>ProjectReferenceReader</c>: the finding of an
/// undeclared read, and the <c>SY-LOAD</c> tool problem of a project file MSBuild cannot evaluate. Every row fails on the base commit, where the SYA1004 pass
/// does not exist (the pass reports nothing, and the evaluation of the test project file is never attempted).
/// The rows evaluate project files in this process, and the evaluation enters the process-wide build-host environment (#1369,
/// <c>BuildHostEnvironment</c>: the whole environment is replaced for its duration): the class runs in the non-parallel environment collection.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class RepositoryReadRulePassesTests : IAsyncLifetime
{
    private readonly TempDirectory _temp = new();

    // MSBuild is registered in this process by the first in-process load child (InProcessMsBuild) before any row runs.
    public async ValueTask InitializeAsync() => await InProcessMsBuild.RegisterAsync();

    public ValueTask DisposeAsync()
    {
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Source(string expression)
        => "using System.IO;\n\nnamespace Fix;\n\npublic static class Reads\n{\n    public static void Run()\n    {\n        string result = " + expression + ";\n    }\n}\n";

    // The rule pass as the run calls it (`RulePasses.Run`): an undeclared read of a test project is a SYA1004 finding and no tool problem.
    [Fact]
    public void TheRulePasses_ReportTheUndeclaredReadOfATestProject()
    {
        string project = WriteTestProject("Passes.Tests", "<Project>\n</Project>\n", "Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")");

        (List<Finding> findings, List<ToolProblem> problems) = RunPasses(project);

        Assert.Empty(problems);
        Finding finding = Assert.Single(findings, found => found.RuleId is "SYA1004");
        Assert.Equal("Passes.Tests/Reads.cs", finding.Path);
    }

    // A project file MSBuild cannot evaluate is a `SY-LOAD` tool problem naming the project, not a clean project: the run stops there and reports no finding.
    [Fact]
    public void TheRulePasses_ReportAProjectFileThatCannotBeEvaluatedAsAToolProblem()
    {
        string project = WriteTestProject("Broken.Tests", "<Project>\n  <ItemGroup>\n", "Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")");

        (List<Finding> findings, List<ToolProblem> problems) = RunPasses(project);

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SY-LOAD", problem.Id);
        Assert.Contains("Broken.Tests.csproj", problem.Message, StringComparison.Ordinal);
        Assert.Empty(findings);
    }

    private string WriteTestProject(string name, string projectText, string expression)
    {
        _ = _temp.WriteFile("architecture.yaml", "version: 1\nrules: []\n");
        _ = _temp.WriteFile($"{name}/Reads.cs", Source(expression));
        return _temp.WriteFile($"{name}/{name}.csproj", projectText);
    }

    private static LoadedProject LoadedFrom(string projectFile)
    {
        string name = Path.GetFileNameWithoutExtension(projectFile);
        string sourceFile = Path.Combine(Path.GetDirectoryName(projectFile)!, "Reads.cs");
        SyntaxTree tree = CSharpSyntaxTree.ParseText(File.ReadAllText(sourceFile), path: sourceFile, cancellationToken: Token);
        return new LoadedProject(name, projectFile, name, IsTestProject: true, ProjectId.CreateNewId(name), CSharpCompilation.Create(name, [tree]));
    }

    private static ProjectGraph EmptyGraph() => new(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private (List<Finding> Findings, List<ToolProblem> Problems) RunPasses(string projectFile)
    {
        Assert.True(InProcessMsBuild.Registered);
        using AdhocWorkspace workspace = new();
        using ProjectReferenceReader reader = new();
        // The pin's read of the root manifest, as every Ok the loader returns carries it (RulePasses requires it, #1419).
        LoadOutcome.Ok loaded = new(new LoadedSolution(workspace.CurrentSolution, [LoadedFrom(projectFile)]), [])
        {
            PinnedManifest = PinnedManifest.Read(Path.Combine(_temp.Path, "architecture.yaml"), _temp.Path),
        };
        List<Finding> findings = [];
        List<ToolProblem> problems = [];

        RulePasses.Run(loaded, EmptyGraph(), reader, allowedProjectPaths: null, _temp.Path, findings, problems, Token);

        return (findings, problems);
    }
}
