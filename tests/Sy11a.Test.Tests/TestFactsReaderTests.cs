using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class TestFactsReaderTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    // Review fix f1f2 follow-up: a facts line of the current writer round-trips every field into its own place - the
    // tier, the run-alone flag and the memory megabytes included, the two flags out of their sentinel.
    [Fact]
    public void Read_ParsesAllFacts()
    {
        _ = _temp.WriteFile("a.test.txt", string.Join('\n',
            "project=/repo/src/A/A.csproj",
            "isTestProject=[true]",
            "isTestingPlatformApplication=[True]",
            "tier=small",
            "targetPath=/repo/src/A/bin/A.dll",
            "targetFrameworks=net9.0%3Bnet10.0",
            "langVersion=13.0",
            "targetFramework=net10.0",
            "runAlone=true",
            "memoryMb=2048"));

        TestProjectFacts facts = Assert.Single(TestFactsReader.Read(_temp.Path));

        Assert.Equal(
            new TestProjectFacts("/repo/src/A/A.csproj", "true", "True", "small", "/repo/src/A/bin/A.dll", "net9.0;net10.0", "13.0", "net10.0", "true", "2048"),
            facts);
    }

    // #1284: the memoryMb key of the facts file is the project's Sy11aTestMemoryMb; a file without it reads empty.
    [Fact]
    public void Read_TheMemoryMegabytes()
    {
        _ = _temp.WriteFile("a.test.txt", string.Join('\n', "project=/repo/A.csproj", "tier=large", "memoryMb=2048", "runAlone=true"));
        _ = _temp.WriteFile("b.test.txt", string.Join('\n', "project=/repo/B.csproj", "tier=large"));

        IReadOnlyList<TestProjectFacts> facts = TestFactsReader.Read(_temp.Path);

        Assert.Equal("2048", Assert.Single(facts, static f => f.ProjectPath is "/repo/A.csproj").MemoryMb);
        Assert.Equal(string.Empty, Assert.Single(facts, static f => f.ProjectPath is "/repo/B.csproj").MemoryMb);
    }

    [Fact]
    public void Read_UnescapesLangVersionAndTargetFramework()
    {
        _ = _temp.WriteFile("a.test.txt", string.Join('\n',
            "project=/repo/A.csproj",
            "langVersion=1%253%3B4",
            "targetFramework=net10.0%7Clinux"));

        TestProjectFacts facts = Assert.Single(TestFactsReader.Read(_temp.Path));

        Assert.Equal("1%3;4", facts.LangVersion);
        Assert.Equal("net10.0|linux", facts.TargetFramework);
    }

    [Fact]
    public void Read_OlderFactsWithoutLangVersionAndTargetFramework_GiveEmptyStrings()
    {
        _ = _temp.WriteFile("a.test.txt", string.Join('\n',
            "project=/repo/A.csproj",
            "isTestProject=true",
            "targetFrameworks=net10.0"));

        TestProjectFacts facts = Assert.Single(TestFactsReader.Read(_temp.Path));

        Assert.Equal(string.Empty, facts.LangVersion);
        Assert.Equal(string.Empty, facts.TargetFramework);
    }

    [Fact]
    public void Read_UnescapesValues_WithPercentFirst()
    {
        _ = _temp.WriteFile("a.test.txt", string.Join('\n',
            "project=/repo/a%7Cb%3Bc%25d%0Ae%0Df.csproj",
            "tier=%2541"));

        TestProjectFacts facts = Assert.Single(TestFactsReader.Read(_temp.Path));

        Assert.Equal("/repo/a|b;c%d\ne\rf.csproj", facts.ProjectPath);
        Assert.Equal("%41", facts.Tier);
    }

    // The two untrimmed test flags carry their space and tab escaped (%20, %09), so the item split of the facts line
    // cannot trim them; the reader decodes them in one pass, and an escaped percent (%25) is never decoded a second time.
    [Theory]
    [InlineData("%20true%20", " true ")]
    [InlineData("%09true%09", "\ttrue\t")]
    [InlineData("%2520%20", "%20 ")]
    [InlineData("%2509%09", "%09\t")]
    [InlineData("%41%20%2", "%41 %2")]
    public void Read_DecodesTheSpaceAndTabOfTheTestFlags_InOnePass(string escaped, string value)
        => Assert.Equal((value, value), FlagsOf(escaped));

    // Review fix f1f2: the two untrimmed flags arrive inside the writer's `[`...`]` sentinel; the reader strips exactly that
    // one pair (after the unescape), so a value that itself begins with `[` or ends with `]` keeps its own brackets.
    [Theory]
    [InlineData("[true]", "true")]
    [InlineData("[%20true%20]", " true ")]
    [InlineData("[]", "")]
    [InlineData("[[a]]", "[a]")]
    [InlineData("[[a]", "[a")]
    [InlineData("[a]]", "a]")]
    public void Read_StripsTheSentinelOfTheTestFlags_AndNothingMore(string written, string value)
        => Assert.Equal((value, value), FlagsOf(written));

    // A facts line of the format before the sentinel reads as written: a flag without the bracket pair around it is
    // kept whole, a lone bracket included, and the sentinel is the two flags' alone - no other key loses a bracket.
    [Theory]
    [InlineData("true", "true")]
    [InlineData("%20true%20", " true ")]
    [InlineData("[", "[")]
    [InlineData("[a", "[a")]
    [InlineData("a]", "a]")]
    public void Read_AnOldLineWithoutTheSentinel_ReadsAsWritten(string written, string value)
    {
        _ = _temp.WriteFile("t.test.txt", string.Join('\n', "project=/repo/T.csproj", "tier=[small]"));

        Assert.Equal((value, value), FlagsOf(written));
        Assert.Equal("[small]", Assert.Single(TestFactsReader.Read(_temp.Path), static f => f.ProjectPath is "/repo/T.csproj").Tier);
    }

    // The two flags of a facts file whose isTestProject and isTestingPlatformApplication are both written as given.
    private (string IsTestProject, string IsTestingPlatformApplication) FlagsOf(string written)
    {
        _ = _temp.WriteFile("a.test.txt", string.Join('\n', "project=/repo/A.csproj", "isTestProject=" + written, "isTestingPlatformApplication=" + written));
        TestProjectFacts facts = Assert.Single(TestFactsReader.Read(_temp.Path), static f => f.ProjectPath is "/repo/A.csproj");
        return (facts.IsTestProject, facts.IsTestingPlatformApplication);
    }

    [Fact]
    public void Read_SkipsFilesWithoutProject_AndOtherFiles()
    {
        _ = _temp.WriteFile("a.test.txt", "tier=small");
        _ = _temp.WriteFile("b.ref.txt", "project=/repo/B.csproj");
        _ = _temp.WriteFile("c.test.txt", "project=/repo/C.csproj");

        TestProjectFacts facts = Assert.Single(TestFactsReader.Read(_temp.Path));

        Assert.Equal("/repo/C.csproj", facts.ProjectPath);
    }

    [Fact]
    public void Read_ReturnsOneEntryPerFile()
    {
        _ = _temp.WriteFile("a.test.txt", "project=/repo/A.csproj");
        _ = _temp.WriteFile("b.test.txt", "project=/repo/A.csproj");

        Assert.Equal(2, TestFactsReader.Read(_temp.Path).Count);
    }
}
