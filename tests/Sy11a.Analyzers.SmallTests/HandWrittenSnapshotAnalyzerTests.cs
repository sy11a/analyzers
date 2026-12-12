using Sy11a.Analyzers.TestGate;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// SYT0007 in process: a configuration-switched write to a stored file that the same method also reads to compare.
/// </summary>
public sealed class HandWrittenSnapshotAnalyzerTests
{
    private const string GoldenAssert = """
        public static class Golden
        {
            public static void GoldenAssert(string path, string actual)
            {
                if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") is "1")
                {
                    File.WriteAllText(path, actual);
                    return;
                }

                if (!File.Exists(path))
                {
                    throw new InvalidOperationException("missing");
                }

                string expected = File.ReadAllText(path);
                if (expected != actual)
                {
                    throw new InvalidOperationException("differs");
                }
            }
        }
        """;

    private static async Task<TestGateAnalyzerHarness.Finding> SingleAsync(string source) =>
        Assert.Single(await TestGateAnalyzerHarness.AnalyzeAsync(new HandWrittenSnapshotAnalyzer(), source, TestGateAnalyzerHarness.TestProject()));

    [Fact]
    public async Task GoldenAssertShape_IsReportedAtTheIfAndNamesThePathAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync(GoldenAssert);

        Assert.Equal("SYT0007", finding.Id);
        Assert.Equal(5, finding.Line);
        Assert.Contains("overwrites 'path'", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GoldenAssertShape_IsReportedInTestSupportTooAsync()
    {
        TestGateAnalyzerHarness.Finding finding = Assert.Single(await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenSnapshotAnalyzer(), GoldenAssert, TestGateAnalyzerHarness.TestSupport()));

        Assert.Equal("SYT0007", finding.Id);
    }

    [Fact]
    public async Task GoldenAssertShape_IsNotReportedOutsideATestProjectAsync()
    {
        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenSnapshotAnalyzer(), GoldenAssert, TestGateAnalyzerHarness.NotATestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task AppContextSwitchVariant_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Golden
            {
                public static void Check(string path, string actual)
                {
                    if (AppContext.TryGetSwitch("Update", out bool update) && update)
                    {
                        File.WriteAllText(path, actual);
                    }

                    if (File.ReadAllText(path) != actual)
                    {
                        throw new InvalidOperationException("differs");
                    }
                }
            }
            """);

        Assert.Equal("SYT0007", finding.Id);
        Assert.Equal(5, finding.Line);
    }

    [Fact]
    public async Task FileCopyOfTheActualOverTheStoredPath_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Golden
            {
                public static void Check(string actual, string path)
                {
                    if (Environment.GetEnvironmentVariable("UPDATE") is not null)
                    {
                        File.Copy(actual, path, overwrite: true);
                    }

                    if (File.ReadAllText(path) != File.ReadAllText(actual))
                    {
                        throw new InvalidOperationException("differs");
                    }
                }
            }
            """);

        Assert.Equal("SYT0007", finding.Id);
    }

    [Fact]
    public async Task CompareWithoutAConditionalWrite_IsNotReportedAsync()
    {
        const string Source = """
            public static class Golden
            {
                public static void Check(string path, string actual)
                {
                    if (File.ReadAllText(path) != actual)
                    {
                        throw new InvalidOperationException("differs");
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenSnapshotAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task WriteToAPathFromGetTempPath_IsNotReportedAsync()
    {
        const string Source = """
            public static class Golden
            {
                public static void Check(string actual)
                {
                    string path = Path.Combine(Path.GetTempPath(), "golden.txt");
                    if (Environment.GetEnvironmentVariable("UPDATE") is "1")
                    {
                        File.WriteAllText(path, actual);
                    }

                    if (File.ReadAllText(path) != actual)
                    {
                        throw new InvalidOperationException("differs");
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenSnapshotAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task WriteToAPathFromCreateTempSubdirectory_IsNotReportedAsync()
    {
        const string Source = """
            public static class Golden
            {
                public static void Check(string actual)
                {
                    string path = Directory.CreateTempSubdirectory().FullName;
                    if (Environment.GetEnvironmentVariable("UPDATE") is "1")
                    {
                        File.WriteAllText(path, actual);
                    }

                    if (File.Exists(path) && File.ReadAllText(path) != actual)
                    {
                        throw new InvalidOperationException("differs");
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenSnapshotAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task FileCopyWhereThePathIsTheSource_IsNotReportedAsync()
    {
        const string Source = """
            public static class Golden
            {
                public static void Check(string path, string temp, string actual)
                {
                    if (Environment.GetEnvironmentVariable("KEEP") is "1")
                    {
                        File.Copy(path, temp, overwrite: true);
                    }

                    if (File.ReadAllText(path) != actual)
                    {
                        throw new InvalidOperationException("differs");
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenSnapshotAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task TheCallOnlyInAString_IsNotReportedAsync()
    {
        const string Source = """
            public static class Golden
            {
                public static void Check(string path, string actual)
                {
                    if (Environment.GetEnvironmentVariable("UPDATE") is "1")
                    {
                        Console.WriteLine("File.WriteAllText(path, actual)");
                    }

                    if (File.ReadAllText(path) != actual)
                    {
                        throw new InvalidOperationException("differs");
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenSnapshotAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task ConditionalWriteToAPathThatIsNeverRead_IsNotReportedAsync()
    {
        const string Source = """
            public static class Golden
            {
                public static void Check(string path, string other, string actual)
                {
                    if (Environment.GetEnvironmentVariable("UPDATE") is "1")
                    {
                        File.WriteAllText(path, actual);
                    }

                    if (File.ReadAllText(other) != actual)
                    {
                        throw new InvalidOperationException("differs");
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenSnapshotAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }
}
