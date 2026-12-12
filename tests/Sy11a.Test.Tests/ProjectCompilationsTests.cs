using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class ProjectCompilationsTests : IDisposable
{
    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    [Fact]
    public void NoIndexEntry_GivesNullAndNoProblem()
    {
        List<ToolProblem> problems = [];
        using ProjectCompilations compilations = new(CscEvidenceIndex.Empty, _repo.Path, problems);

        CSharpCompilation? result = compilations.Get(_repo.Combine("App", "App.csproj"), TestContext.Current.CancellationToken);

        Assert.Null(result);
        Assert.Empty(problems);
    }

    [Fact]
    public void MissingSourceFile_GivesOneSytRunProblemWithARepoRelativeProject_AndIsCached()
    {
        string project = _repo.Combine("App", "App.csproj");
        CscEvidenceIndex index = CscEvidenceIndex.Build([EvidenceFactory.Record(EvidenceFactory.CompiledProject(project, "Missing.cs"))]);
        List<ToolProblem> problems = [];
        using ProjectCompilations compilations = new(index, _repo.Path, problems);

        CSharpCompilation? first = compilations.Get(project, TestContext.Current.CancellationToken);
        CSharpCompilation? second = compilations.Get(project, TestContext.Current.CancellationToken);

        Assert.Null(first);
        Assert.Null(second);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("App/App.csproj", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoProjectsSharingAReference_BothCompile()
    {
        string first = _repo.Combine("A", "A.csproj");
        string second = _repo.Combine("B", "B.csproj");
        _ = _repo.WriteFile("A/A.cs", "class A { }");
        _ = _repo.WriteFile("B/B.cs", "class B { }");
        CscEvidenceIndex index = CscEvidenceIndex.Build(
        [
            EvidenceFactory.Record(
                EvidenceFactory.CompiledProject(first, "A.cs"),
                EvidenceFactory.CompiledProject(second, "B.cs")),
        ]);
        List<ToolProblem> problems = [];
        using ProjectCompilations compilations = new(index, _repo.Path, problems);

        CSharpCompilation? a = compilations.Get(first, TestContext.Current.CancellationToken);
        CSharpCompilation? b = compilations.Get(second, TestContext.Current.CancellationToken);

        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.Empty(problems);
        _ = Assert.Single(a.SyntaxTrees);
        Assert.Equal("A", a.AssemblyName);
        Assert.Equal("B", b.AssemblyName);
        Assert.Empty(a.GetDiagnostics(TestContext.Current.CancellationToken).Where(static d => d.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
    }

    [Fact]
    public void Dispose_AfterACompilationWasBuilt_CanBeCalledAgainWithoutThrowing()
    {
        string project = _repo.Combine("A", "A.csproj");
        _ = _repo.WriteFile("A/A.cs", "class A { }");
        CscEvidenceIndex index = CscEvidenceIndex.Build([EvidenceFactory.Record(EvidenceFactory.CompiledProject(project, "A.cs"))]);
        ProjectCompilations compilations = new(index, _repo.Path, []);
        Assert.NotNull(compilations.Get(project, TestContext.Current.CancellationToken));

        compilations.Dispose();
        Exception? second = Record.Exception(() => compilations.Dispose());

        Assert.Null(second);
    }
}
