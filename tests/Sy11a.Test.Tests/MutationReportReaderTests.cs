using System.Text.Json;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

public sealed class MutationReportReaderTests
{
    private const string Report = """
        {
          "schemaVersion": "1",
          "files": {
            "/repo/src/Lib/Calc.cs": {
              "language": "cs",
              "source": "int Add(int a, int b)\r\n{\r\n    return a + b;\r\n}\r\n",
              "mutants": [
                {
                  "id": "1",
                  "mutatorName": "Arithmetic",
                  "replacement": "a - b",
                  "location": { "start": { "line": 3, "column": 12 }, "end": { "line": 3, "column": 17 } },
                  "status": "Survived",
                  "coveredBy": ["t1", "t2", "t1"]
                },
                {
                  "id": "2",
                  "mutatorName": "Block",
                  "replacement": "{}",
                  "location": { "start": { "line": 1, "column": 1 }, "end": { "line": 2, "column": 2 } },
                  "status": "Killed",
                  "coveredBy": ["t1"]
                },
                {
                  "id": "3",
                  "mutatorName": "Statement",
                  "replacement": "",
                  "location": { "start": { "line": 3, "column": 5 }, "end": { "line": 3, "column": 12 } },
                  "status": "NoCoverage"
                }
              ]
            },
            "/repo/src/Lib/Sub/Util.cs": {
              "language": "cs",
              "source": "x == y\n",
              "mutants": [
                {
                  "id": "4",
                  "mutatorName": "Equality",
                  "replacement": "!=",
                  "location": { "start": { "line": 1, "column": 3 }, "end": { "line": 1, "column": 5 } },
                  "status": "CompileError",
                  "coveredBy": ["unknown-id"]
                },
                {
                  "id": "5",
                  "mutatorName": "Identifier",
                  "location": { "start": { "line": 1, "column": 6 }, "end": { "line": 1, "column": 7 } },
                  "status": "Ignored"
                }
              ]
            }
          },
          "testFiles": {
            "/repo/tests/CalcTests.cs": {
              "tests": [
                { "id": "t1", "name": "CalcTests.Adds" },
                { "id": "t2", "name": "CalcTests.AddsNegative" }
              ]
            }
          }
        }
        """;

    private static MutationRunResult Read(string json, string repositoryRoot = "/repo")
        => MutationReportReader.Read(json, "Lib.Tests", "Lib.csproj", "small", repositoryRoot);

    [Fact]
    public void Read_CarriesTheRunIdentity()
    {
        MutationRunResult result = Read(Report);

        Assert.Equal("Lib.Tests", result.TestProject);
        Assert.Equal("Lib.csproj", result.ProductionProject);
        Assert.Equal("small", result.Tier);
    }

    [Fact]
    public void Read_ReturnsTheMutantsInTheReportOrder()
    {
        MutationRunResult result = Read(Report);

        Assert.Equal(
            [
                ("src/Lib/Calc.cs", "Survived"),
                ("src/Lib/Calc.cs", "Killed"),
                ("src/Lib/Calc.cs", "NoCoverage"),
                ("src/Lib/Sub/Util.cs", "CompileError"),
                ("src/Lib/Sub/Util.cs", "Ignored"),
            ],
            result.Mutants.Select(m => (m.File, m.Status)));
    }

    [Fact]
    public void Read_FillsEveryFieldOfASurvivor_AndResolvesTheCoveringTests()
    {
        MutantResult survivor = Read(Report).Mutants[0];
        IReadOnlyList<string> tests = ["CalcTests.Adds", "CalcTests.AddsNegative"];

        Assert.Equal(
            new MutantResult("src/Lib/Calc.cs", 3, 12, 3, 17, "Survived", "Arithmetic", "a + b", "a - b", tests),
            survivor with { CoveringTests = tests });
        Assert.Equal(tests, survivor.CoveringTests, StringComparer.Ordinal);
    }

    [Fact]
    public void Read_CutsAMultiLineOriginalTextAcrossCrlf()
    {
        MutantResult block = Read(Report).Mutants[1];

        Assert.Equal("int Add(int a, int b)\r\n{", block.OriginalText);
        Assert.Equal((1, 1, 2, 2), (block.StartLine, block.StartColumn, block.EndLine, block.EndColumn));
        Assert.Equal("Block", block.Mutator);
        Assert.Equal("{}", block.Replacement);
        Assert.Equal(["CalcTests.Adds"], block.CoveringTests, StringComparer.Ordinal);
    }

    [Fact]
    public void Read_MutantWithoutCoveredBy_HasNoCoveringTestsAndAnEmptyReplacement()
    {
        MutantResult noCoverage = Read(Report).Mutants[2];

        Assert.Equal("NoCoverage", noCoverage.Status);
        Assert.Equal("return ", noCoverage.OriginalText);
        Assert.Equal(string.Empty, noCoverage.Replacement);
        Assert.Empty(noCoverage.CoveringTests);
    }

    [Fact]
    public void Read_ReadsTheSecondFile_WithAnUnknownCoveringIdKeptAsTheName()
    {
        MutantResult compileError = Read(Report).Mutants[3];
        MutantResult ignored = Read(Report).Mutants[4];
        IReadOnlyList<string> tests = ["unknown-id"];

        Assert.Equal(
            new MutantResult("src/Lib/Sub/Util.cs", 1, 3, 1, 5, "CompileError", "Equality", "==", "!=", tests),
            compileError with { CoveringTests = tests });
        Assert.Equal(tests, compileError.CoveringTests, StringComparer.Ordinal);
        Assert.Equal("y", ignored.OriginalText);
        Assert.Equal("Identifier", ignored.Mutator);
        Assert.Equal(string.Empty, ignored.Replacement);
    }

    [Fact]
    public void Read_WithoutARepositoryRoot_NormalizesBackslashes()
    {
        const string json = """{ "files": { "src\\Lib\\A.cs": { "source": "", "mutants": [] } } }""";
        const string withMutant = """
            { "files": { "src\\Lib\\A.cs": { "source": "x", "mutants": [
              { "location": { "start": { "line": 1, "column": 1 }, "end": { "line": 1, "column": 2 } }, "status": "Survived" } ] } } }
            """;

        Assert.Empty(Read(json, repositoryRoot: string.Empty).Mutants);
        Assert.Equal("src/Lib/A.cs", Read(withMutant, repositoryRoot: string.Empty).Mutants[0].File);
    }

    [Fact]
    public void Read_WithoutTestFiles_KeepsTheCoveringIds()
    {
        const string json = """
            { "files": { "/repo/A.cs": { "source": "x", "mutants": [
              { "location": { "start": { "line": 1, "column": 1 }, "end": { "line": 1, "column": 2 } },
                "status": "Survived", "coveredBy": ["t9"] } ] } } }
            """;

        Assert.Equal(["t9"], Read(json).Mutants[0].CoveringTests, StringComparer.Ordinal);
    }

    [Fact]
    public void Read_SpanOutsideTheSource_GivesAnEmptyOriginalText()
    {
        const string json = """
            { "files": { "/repo/A.cs": { "source": "x", "mutants": [
              { "location": { "start": { "line": 9, "column": 1 }, "end": { "line": 9, "column": 4 } }, "status": "Survived" } ] } } }
            """;

        Assert.Equal(string.Empty, Read(json).Mutants[0].OriginalText);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{ "testFiles": {} }""")]
    [InlineData("""{ "files": [] }""")]
    [InlineData("""{ "files": "x" }""")]
    [InlineData("""{ "files": { "/repo/A.cs": { "source": "x" } } }""")]
    [InlineData("""{ "files": { "/repo/A.cs": { "source": "x", "mutants": {} } } }""")]
    [InlineData("""{ "files": { "/repo/A.cs": { "source": "x", "mutants": [ { "status": "Survived" } ] } } }""")]
    [InlineData("""{ "files": { "/repo/A.cs": { "source": "x", "mutants": [ { "location": [] } ] } } }""")]
    [InlineData("""{ "files": { "/repo/A.cs": { "source": "x", "mutants": [ { "location": { "end": { "line": 1, "column": 2 } } } ] } } }""")]
    [InlineData("""{ "files": { "/repo/A.cs": { "source": "x", "mutants": [ { "location": { "start": { "line": 1, "column": 1 } } } ] } } }""")]
    [InlineData("""{ "files": { "/repo/A.cs": { "source": "x", "mutants": [ { "location": { "start": { "line": "1", "column": 1 }, "end": { "line": 1, "column": 2 } } } ] } } }""")]
    [InlineData("""{ "files": { "/repo/A.cs": { "source": "x", "mutants": [ { "location": { "start": { "line": 1 }, "end": { "line": 1, "column": 2 } } } ] } } }""")]
    [InlineData("""{ "files": { "/repo/A.cs": { "source": "x", "mutants": [ { "location": { "start": { "line": 99999999999, "column": 1 }, "end": { "line": 1, "column": 2 } } } ] } } }""")]
    public void Read_MalformedReport_ThrowsAJsonException(string json)
        => _ = Assert.Throws<JsonException>(() => Read(json));

    [Theory]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("1")]
    public void Read_TestFilesOfTheWrongKind_ThrowsAJsonException(string testFiles)
    {
        string json = $$"""{ "files": {}, "testFiles": {{testFiles}} }""";

        _ = Assert.Throws<JsonException>(() => Read(json));
    }

    [Fact]
    public void Read_TextThatIsNotJson_ThrowsAJsonException()
        => _ = Assert.ThrowsAny<JsonException>(() => Read("{ not json"));
}
