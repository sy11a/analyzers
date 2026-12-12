using Sy11a.Arch.Cli;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The structural candidates of D21 for given root types (0005 P3): the pair loop looks at every other type, not only at the ones after the root in the index.
/// </summary>
public sealed class StructuralCandidatesTests
{
    private const string RepositoryRoot = "/work";

    private const string Worker = "namespace N { public interface IWorker { void Run(); void Stop(); } }\n";

    private const string Aaa = "namespace N { public class Aaa : IWorker { public void Run() { } public void Stop() { } } }\n";

    private const string Zzz = "namespace N { public class Zzz : IWorker { public void Run() { } public void Stop() { } } }\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The project App: the interface IWorker and its two implementations Aaa and Zzz.
    private static ProjectSpec AppProject()
    {
        SourceFile[] files = [new("Worker.cs", Worker), new("Aaa.cs", Aaa), new("Zzz.cs", Zzz)];
        return new ProjectSpec("App", IsTest: false, files);
    }

    [Fact]
    public async Task ComputeForRootTypeIds_AMatchThatSortsBeforeTheRootIsFoundAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync([AppProject()], Token);

        IReadOnlyList<StructuralCandidate> candidates = StructuralCandidates.ComputeForRootTypeIds(solution.Loaded, ["T:N.Zzz"], RepositoryRoot, Token);

        StructuralCandidate candidate = Assert.Single(candidates);
        Assert.Equal("T:N.Zzz", candidate.RootTypeId);
        Assert.Equal("T:N.Aaa", candidate.OtherTypeId);
        Assert.Equal("App/Aaa.cs", candidate.OtherRelative);
        Assert.Equal(1.0, candidate.Score);
    }

    [Fact]
    public async Task ComputeForRootTypeIds_TwoRootsThatMatchEachOtherGiveTheirPairOnceAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync([AppProject()], Token);

        IReadOnlyList<StructuralCandidate> candidates = StructuralCandidates.ComputeForRootTypeIds(solution.Loaded, ["T:N.Zzz", "T:N.Aaa"], RepositoryRoot, Token);

        StructuralCandidate candidate = Assert.Single(candidates);
        Assert.Equal("T:N.Aaa", candidate.RootTypeId);
        Assert.Equal("T:N.Zzz", candidate.OtherTypeId);
    }

    [Fact]
    public async Task ComputeForRootTypeIds_AnIdThatIsNotATypeOfTheSolutionIsSkippedAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync([AppProject()], Token);

        IReadOnlyList<StructuralCandidate> candidates = StructuralCandidates.ComputeForRootTypeIds(solution.Loaded, ["M:N.Zzz.Run", "T:N.Nope"], RepositoryRoot, Token);

        Assert.Empty(candidates);
    }

    [Fact]
    public async Task Compute_ForChangedLinesFindsTheMatchThatSortsBeforeTheChangedTypeAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync([AppProject()], Token);
        ChangedLines changed = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["App/Zzz.cs"] = new ChangedFileLines(WholeFile: true, []),
        }, NoRepositoryRoot.Value);

        IReadOnlyList<StructuralCandidate> candidates = StructuralCandidates.Compute(solution.Loaded, changed, RepositoryRoot, Token);

        StructuralCandidate candidate = Assert.Single(candidates);
        Assert.Equal("T:N.Zzz", candidate.RootTypeId);
        Assert.Equal("T:N.Aaa", candidate.OtherTypeId);
    }
}
