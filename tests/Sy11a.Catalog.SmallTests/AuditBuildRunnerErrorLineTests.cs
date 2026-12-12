using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.SmallTests;

public sealed class AuditBuildRunnerErrorLineTests
{
    [Fact]
    public void FirstErrors_MultiLineOutput_ReturnsOnlyTheErrorLines()
    {
        string output = string.Join('\n',
            "Build started",
            "/src/A.cs(3,5): error CS1002: ; expected [/src/A.csproj]",
            "  warning noise",
            "/src/B.cs(7,1): error CA1234 : something else",
            "Build FAILED.");

        List<string> errors = AuditBuildRunner.FirstErrors(output, 10);

        Assert.Equal(
            [
                "/src/A.cs(3,5): error CS1002: ; expected [/src/A.csproj]",
                "/src/B.cs(7,1): error CA1234 : something else",
            ],
            errors);
    }

    [Fact]
    public void FirstErrors_DuplicateErrorLines_AreReportedOnceAndCappedAtCount()
    {
        const string output = "a.cs: error CS0001: x\na.cs: error CS0001: x\nb.cs: error CS0002: y\nc.cs: error CS0003: z\n";

        List<string> errors = AuditBuildRunner.FirstErrors(output, 2);

        Assert.Equal(["a.cs: error CS0001: x", "b.cs: error CS0002: y"], errors);
    }

    [Fact]
    public void FirstErrors_CrlfOutput_ReturnsTheErrorLinesWithoutCarriageReturns()
    {
        const string output = "a.cs(1,1): error CA1234: x\r\nok\r\nb.cs: error CS0001: y\r\n";

        List<string> errors = AuditBuildRunner.FirstErrors(output, 10);

        Assert.Equal(["a.cs(1,1): error CA1234: x", "b.cs: error CS0001: y"], errors);
    }

    [Fact]
    public void FirstErrors_MixedLineEndingsAndUnterminatedLastLine_ReturnsAllErrorLines()
    {
        const string output = "a.cs: error CS0001: x\r\nnoise\nb.cs: error CS0002: y\nnoise\r\nc.cs: error CS0003: z";

        List<string> errors = AuditBuildRunner.FirstErrors(output, 10);

        Assert.Equal(["a.cs: error CS0001: x", "b.cs: error CS0002: y", "c.cs: error CS0003: z"], errors);
    }

    [Fact]
    public void FirstErrors_DuplicatesDifferingOnlyInLineEnding_AreReportedOnce()
    {
        const string output = "a.cs: error CS0001: x\r\na.cs: error CS0001: x\n";

        List<string> errors = AuditBuildRunner.FirstErrors(output, 10);

        Assert.Equal(["a.cs: error CS0001: x"], errors);
    }

    [Fact]
    public void FirstErrors_OutputWithoutErrorLines_FallsBackToTheTail()
    {
        List<string> errors = AuditBuildRunner.FirstErrors("one\r\ntwo\r\nthree\r\n", 2);

        Assert.Equal(["two", "three"], errors);
    }

    [Fact]
    public void FirstErrors_VeryLongNearMatchLine_CompletesWithoutThrowing()
    {
        // Looks like the start of an error line (": error CS") many times, never completes one.
        string output = string.Concat(Enumerable.Repeat(": error CS ", 10_000)) + "\n";

        List<string> errors = AuditBuildRunner.FirstErrors(output, 5);

        _ = Assert.Single(errors);
    }
}
