using System.Globalization;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class CoverageReportReaderByTierTests : IDisposable
{
    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    private string Report(string file, int line, int hits, string condition)
        => string.Create(CultureInfo.InvariantCulture, $"""<coverage><packages><package name="P"><classes><class name="C" filename="{_repo.Path}/{file}"><lines><line number="{line}" hits="{hits}" branch="True" condition-coverage="{condition}" /></lines></class></classes></package></packages></coverage>""");

    private static ProjectRun Run(string directory, string tier)
        => new(directory, "tests/T.csproj", tier, TimeSpan.Zero, []);

    [Fact]
    public void SmallAndAllTiers_AreMergedSeparately_AndTheRetryDirectoryIsIgnored()
    {
        _ = _repo.WriteFile("small/coverage.cobertura.1.xml", Report("src/A.cs", 10, 1, "50% (1/2)"));
        _ = _repo.WriteFile("small/retry/coverage.cobertura.9.xml", Report("src/Retry.cs", 10, 1, "50% (1/2)"));
        _ = _repo.WriteFile("medium/coverage.cobertura.2.xml", Report("src/A.cs", 10, 3, "100% (2/2)"));
        _ = _repo.WriteFile("medium/coverage.cobertura.3.xml", Report("src/B.cs", 20, 1, "50% (1/2)"));

        (FileCoverage all, FileCoverage small) = CoverageReportReader.ReadByTier(
            [Run(_repo.Combine("small"), "small"), Run(_repo.Combine("medium"), "medium")],
            _repo.Path);

        Assert.Equal(["src/A.cs"], small.Files.Keys, StringComparer.Ordinal);
        Assert.Equal(new BranchCount(1, 2), small.Branches["src/A.cs"][10]);
        Assert.Equal(["src/A.cs", "src/B.cs"], all.Files.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(new BranchCount(2, 2), all.Branches["src/A.cs"][10]);
        Assert.Equal(3, all.Files["src/A.cs"][10]);
        Assert.False(all.Files.ContainsKey("src/Retry.cs"));
    }

    [Fact]
    public void AMalformedReport_IsSkipped_AndDoesNotThrow()
    {
        _ = _repo.WriteFile("small/coverage.cobertura.1.xml", "<coverage><unclosed>");
        _ = _repo.WriteFile("small/coverage.cobertura.2.xml", Report("src/A.cs", 10, 1, "50% (1/2)"));

        (FileCoverage all, FileCoverage small) = CoverageReportReader.ReadByTier([Run(_repo.Combine("small"), "small")], _repo.Path);

        Assert.Equal(["src/A.cs"], all.Files.Keys, StringComparer.Ordinal);
        Assert.Equal(["src/A.cs"], small.Files.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void AMissingResultsDirectory_GivesEmptyCoverage()
    {
        (FileCoverage all, FileCoverage small) = CoverageReportReader.ReadByTier([Run(_repo.Combine("absent"), "small")], _repo.Path);

        Assert.Empty(all.Files);
        Assert.Empty(small.Files);
    }
}
