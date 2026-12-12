using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// The facts the real `sy11a-test.targets` records per project (`.test.txt`), written by the real `dotnet restore` and
// `dotnet msbuild` of the `--full` graph read. #1282 (ruling 3): IsTestProject and IsTestingPlatformApplication are
// recorded untrimmed, as MSBuild compares them, so a padded ' true ' is no test project; the tier keeps its trim. Both pads
// survive the facts line's split into items: the targets escape a space and a tab of the two flags, the reader decodes them.
// #1284: Sy11aTestMemoryMb is recorded (trimmed) and becomes the project's memory threshold; absent is the default.
[Collection(ConsoleCollection.Name)]
public sealed class TestFactsTargetsTests : IDisposable
{
    private const long Megabyte = 1024L * 1024;

    private readonly GraphReadRepository _repo = new();

    public void Dispose() => _repo.Dispose();

    private string RepositoryRoot => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_repo.Project("Plain.Tests"))!, "..", ".."));

    [Fact]
    public async Task GraphRead_RecordsTheTestFlagsUntrimmed_TheTierTrimmed_AndTheMemoryMegabytesAsync()
    {
        _repo.WriteProject("Plain.Tests", GraphReadRepository.ProjectXml(GraphReadRepository.SmallTestProperties));
        _repo.WriteProject("Padded.Tests", GraphReadRepository.ProjectXml(
            "<IsTestProject> true </IsTestProject><Sy11aTestTier> small </Sy11aTestTier>"));
        _repo.WriteProject("PaddedMtp.Tests", GraphReadRepository.ProjectXml(
            "<IsTestingPlatformApplication> true </IsTestingPlatformApplication><Sy11aTestTier>small</Sy11aTestTier>"));
        _repo.WriteProject("Large.Tests", GraphReadRepository.ProjectXml(
            "<IsTestProject>true</IsTestProject><Sy11aTestTier> large </Sy11aTestTier><Sy11aTestMemoryMb> 2048 </Sy11aTestMemoryMb>"));

        _ = await _repo.ReadTargetAsync(_repo.WriteSolution("Plain.Tests", "Padded.Tests", "PaddedMtp.Tests", "Large.Tests"));

        IReadOnlyList<TestProjectFacts> facts = TestFactsReader.Read(_repo.GraphDirectory);
        TestProjectFacts padded = Assert.Single(facts, f => f.ProjectPath == _repo.Project("Padded.Tests"));
        TestProjectFacts paddedMtp = Assert.Single(facts, f => f.ProjectPath == _repo.Project("PaddedMtp.Tests"));
        TestProjectFacts large = Assert.Single(facts, f => f.ProjectPath == _repo.Project("Large.Tests"));
        TestProjectFacts plain = Assert.Single(facts, f => f.ProjectPath == _repo.Project("Plain.Tests"));
        // Both pads survive, the leading and the trailing one.
        Assert.Equal(" true ", padded.IsTestProject);
        Assert.Equal("small", padded.Tier);
        Assert.Equal(" true ", paddedMtp.IsTestingPlatformApplication);
        Assert.Equal(("large", "2048"), (large.Tier, large.MemoryMb));
        Assert.Equal(string.Empty, plain.MemoryMb);

        List<ToolProblem> problems = [];
        List<TestProject> selected = TestProjectSelector.Select(facts, allowedProjectPaths: null, RepositoryRoot, problems);

        Assert.Empty(problems);
        Assert.Equal(
            [("Large.Tests", 2048 * Megabyte), ("Plain.Tests", TestMemoryGuard.DefaultThresholdBytes)],
            selected.Select(static p => (p.Name, p.MemoryThresholdBytes)).OrderBy(static p => p.Name, StringComparer.Ordinal));
    }

    // A tab pad of the two untrimmed flags survives the item split as a space pad does: the targets escape it (%2509),
    // the reader decodes it.
    [Fact]
    public async Task GraphRead_KeepsATabPadOfTheTestFlagsAsync()
    {
        (string, string) flags = await FlagsReadFromAsync(
            "<IsTestProject>\ttrue\t</IsTestProject><IsTestingPlatformApplication>\t true\t </IsTestingPlatformApplication>");

        Assert.Equal(("\ttrue\t", "\t true\t "), flags);
    }

    // Review fix f1f2: the item split trims every Unicode whitespace, so the two flags travel inside a sentinel: a
    // vertical tab (U+000B, spelled %0B - XML cannot carry it) and a no-break space (U+00A0) on either side survive.
    [Fact]
    public async Task GraphRead_KeepsEveryUnicodePadOfTheTestFlagsAsync()
    {
        (string, string) flags = await FlagsReadFromAsync(
            "<IsTestProject>%0Btrue\u00A0</IsTestProject><IsTestingPlatformApplication>\u00A0true%0B</IsTestingPlatformApplication>");

        Assert.Equal(("\vtrue\u00A0", "\u00A0true\v"), flags);
    }

    // The two test flags the real graph read records for the one small project of the given test-flag properties.
    private async Task<(string IsTestProject, string IsTestingPlatformApplication)> FlagsReadFromAsync(string flagProperties)
    {
        _repo.WriteProject("Flags.Tests", GraphReadRepository.ProjectXml(flagProperties + "<Sy11aTestTier>small</Sy11aTestTier>"));

        _ = await _repo.ReadTargetAsync(_repo.WriteSolution("Flags.Tests"));

        TestProjectFacts facts = Assert.Single(TestFactsReader.Read(_repo.GraphDirectory));
        return (facts.IsTestProject, facts.IsTestingPlatformApplication);
    }
}
