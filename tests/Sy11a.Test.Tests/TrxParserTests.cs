using System.Globalization;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class TrxParserTests : IDisposable
{
    private const string Ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Trx(string xml) => _temp.WriteFile("run.trx", xml);

    [Fact]
    public void Parse_ReadsPassedAndFailedResults()
    {
        string path = Trx($"""
            <TestRun xmlns="{Ns}">
              <Results>
                <UnitTestResult testName="Tests.Ok" outcome="Passed" />
                <UnitTestResult testName="Tests.Bad" outcome="Failed">
                  <Output><ErrorInfo><Message>first line
            second line</Message><StackTrace>at X</StackTrace></ErrorInfo></Output>
                </UnitTestResult>
              </Results>
            </TestRun>
            """);

        IReadOnlyList<TrxTestResult> results = TrxParser.ParseText(File.ReadAllText(path));

        Assert.Equal(2, results.Count);
        Assert.Equal(new TrxTestResult(TestName: "Tests.Ok", Outcome: "Passed", Message: null, MethodKey: null), results[0]);
        Assert.Equal("Tests.Bad", results[1].TestName);
        Assert.Equal("Failed", results[1].Outcome);
        Assert.StartsWith("first line", results[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_IgnoresInnerResults()
    {
        string path = Trx($"""
            <TestRun xmlns="{Ns}">
              <Results>
                <UnitTestResult testName="Tests.Outer" outcome="Passed">
                  <InnerResults>
                    <UnitTestResult testName="Tests.Inner" outcome="Failed" />
                  </InnerResults>
                </UnitTestResult>
              </Results>
            </TestRun>
            """);

        IReadOnlyList<TrxTestResult> results = TrxParser.ParseText(File.ReadAllText(path));

        TrxTestResult only = Assert.Single(results);
        Assert.Equal("Tests.Outer", only.TestName);
    }

    [Fact]
    public void Parse_ReturnsNothing_ForForeignNamespace()
    {
        string path = Trx("""
            <TestRun xmlns="http://example.test/other">
              <Results><UnitTestResult testName="Tests.Bad" outcome="Failed" /></Results>
            </TestRun>
            """);

        Assert.Empty(TrxParser.ParseText(File.ReadAllText(path)));
    }

    [Fact]
    public void Parse_ThrowsXmlException_ForMalformedXml()
    {
        string path = Trx("<TestRun><Results>");

        _ = Assert.Throws<System.Xml.XmlException>(() => TrxParser.ParseText(File.ReadAllText(path)));
    }

    private const string IdOne = "11111111-1111-1111-1111-111111111111";
    private const string IdTwo = "22222222-2222-2222-2222-222222222222";

    private string TrxWithDefinitions(string definitions, string results)
    {
        return Trx($"""
            <TestRun xmlns="{Ns}">
              <Results>{results}</Results>
              {definitions}
            </TestRun>
            """);
    }

    [Fact]
    public void Parse_FillsMethodKey_FromTheMatchingUnitTest_WithoutTheTheoryArguments()
    {
        string path = TrxWithDefinitions(
            $"""<TestDefinitions><UnitTest name="M (x: 1)" id="{IdOne}"><TestMethod className="Ns.Tests" name="M" /></UnitTest></TestDefinitions>""",
            $"""<UnitTestResult testId="{IdOne}" testName="M (x: 1)" outcome="Passed" />""");

        TrxTestResult result = Assert.Single(TrxParser.ParseText(File.ReadAllText(path)));

        Assert.Equal("M (x: 1)", result.TestName);
        Assert.Equal("Ns.Tests.M", result.MethodKey);
    }

    [Fact]
    public void Parse_GivesTheoryRowsOfOneMethodTheSameKey()
    {
        string path = TrxWithDefinitions(
            $"""
            <TestDefinitions>
              <UnitTest name="M (x: 1)" id="{IdOne}"><TestMethod className="Ns.Tests" name="M" /></UnitTest>
              <UnitTest name="M (x: 2)" id="{IdTwo}"><TestMethod className="Ns.Tests" name="M" /></UnitTest>
            </TestDefinitions>
            """,
            $"""
            <UnitTestResult testId="{IdOne}" testName="M (x: 1)" outcome="Passed" />
            <UnitTestResult testId="{IdTwo}" testName="M (x: 2)" outcome="Failed" />
            """);

        IReadOnlyList<TrxTestResult> results = TrxParser.ParseText(File.ReadAllText(path));

        Assert.Equal(2, results.Count);
        Assert.Equal("Ns.Tests.M", results[0].MethodKey);
        Assert.Equal("Ns.Tests.M", results[1].MethodKey);
    }

    [Fact]
    public void Parse_KeepsThePlusOfANestedClass()
    {
        string path = TrxWithDefinitions(
            $"""<TestDefinitions><UnitTest id="{IdOne}"><TestMethod className="Ns.Outer+Inner" name="M" /></UnitTest></TestDefinitions>""",
            $"""<UnitTestResult testId="{IdOne}" testName="M" outcome="Passed" />""");

        Assert.Equal("Ns.Outer+Inner.M", Assert.Single(TrxParser.ParseText(File.ReadAllText(path))).MethodKey);
    }

    [Theory]
    [InlineData("noTestId")]
    [InlineData("noMatchingUnitTest")]
    [InlineData("noTestMethod")]
    [InlineData("emptyClassName")]
    [InlineData("emptyName")]
    [InlineData("noTestDefinitions")]
    public void Parse_LeavesMethodKeyNull_WhenTheTrxDoesNotCarryIt(string scenario)
    {
        string definitions = scenario switch
        {
            "noTestDefinitions" => string.Empty,
            "noMatchingUnitTest" => $"""<TestDefinitions><UnitTest id="{IdTwo}"><TestMethod className="Ns.Tests" name="M" /></UnitTest></TestDefinitions>""",
            "noTestMethod" => $"""<TestDefinitions><UnitTest id="{IdOne}" /></TestDefinitions>""",
            "emptyClassName" => $"""<TestDefinitions><UnitTest id="{IdOne}"><TestMethod className="" name="M" /></UnitTest></TestDefinitions>""",
            "emptyName" => $"""<TestDefinitions><UnitTest id="{IdOne}"><TestMethod className="Ns.Tests" name="" /></UnitTest></TestDefinitions>""",
            _ => $"""<TestDefinitions><UnitTest id="{IdOne}"><TestMethod className="Ns.Tests" name="M" /></UnitTest></TestDefinitions>""",
        };
        string testId = scenario is "noTestId" ? string.Empty : $"""testId="{IdOne}" """;
        string path = TrxWithDefinitions(definitions, $"""<UnitTestResult {testId}testName="M" outcome="Failed" />""");

        TrxTestResult result = Assert.Single(TrxParser.ParseText(File.ReadAllText(path)));

        Assert.Equal("M", result.TestName);
        Assert.Equal("Failed", result.Outcome);
        Assert.Null(result.MethodKey);
    }

    [Fact]
    public void Parse_ReturnsNothing_WithoutResultsElement()
    {
        string path = Trx($"""<TestRun xmlns="{Ns}"><ResultSummary /></TestRun>""");

        Assert.Empty(TrxParser.ParseText(File.ReadAllText(path)));
    }

    [Theory]
    [InlineData("00:00:01.2345678", 12345678L)]
    [InlineData("00:01:00", 600000000L)]
    public void ParseDuration_ParsesTheTrxFormat(string text, long ticks)
        => Assert.Equal(TimeSpan.FromTicks(ticks), TrxParser.ParseDuration(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    public void ParseDuration_GivesNull_ForMissingOrUnparsableText(string? text)
        => Assert.Null(TrxParser.ParseDuration(text));

    [Fact]
    public void ParseDuration_ParsesTheSame_UnderGermanCulture()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            Assert.Equal(TimeSpan.FromTicks(12345678L), TrxParser.ParseDuration("00:00:01.2345678"));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Parse_FillsDuration_FromTheDurationAttribute_AndLeavesItNullWithoutOne()
    {
        string path = Trx($"""
            <TestRun xmlns="{Ns}">
              <Results>
                <UnitTestResult testName="Tests.Timed" outcome="Passed" duration="00:00:01.5000000" />
                <UnitTestResult testName="Tests.Untimed" outcome="Passed" />
              </Results>
            </TestRun>
            """);

        IReadOnlyList<TrxTestResult> results = TrxParser.ParseText(File.ReadAllText(path));

        Assert.Equal(TimeSpan.FromSeconds(1.5), results[0].Duration);
        Assert.Null(results[1].Duration);
    }
}
