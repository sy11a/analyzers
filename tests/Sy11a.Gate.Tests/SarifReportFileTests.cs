using System.Reflection;
using System.Reflection.Emit;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The shared SARIF report flow of every gate (#794 PR2): the output path resolution, the write with its success and refusal endings,
/// and the unknown-root rule (issue #702).
/// </summary>
public sealed class SarifReportFileTests
{
    private const string ToolName = "sy11a-fake";

    private static CheckReport Report(int exitCode = 0, CheckStatus status = CheckStatus.Clean, params ToolProblem[] problems)
        => new(status, exitCode, [], [], problems, []);

    private sealed class Run
    {
        public StringWriter Stdout { get; } = new();

        public StringWriter Stderr { get; } = new();

        public SarifReportTool Tool => new(ToolName, "1.2.3", Stdout, Stderr);

        public string LastLine => ReportRefusal.LastLine(Stdout.ToString());
    }

    [Fact]
    public void ResolveOutputPath_TheDefaultIsUnderTheArtifactsOfTheToolInTheRoot()
    {
        using TempDirectory root = new();
        Run run = new();

        string path = SarifReportFile.ResolveOutputPath(output: null, root.Path, run.Tool, "check.sarif");

        Assert.Equal(root.Combine("artifacts", ToolName, "check.sarif"), path);
    }

    [Fact]
    public void ResolveOutputPath_ARelativeOutputIsRelativeToTheRoot()
    {
        using TempDirectory root = new();
        Run run = new();

        string path = SarifReportFile.ResolveOutputPath(Path.Combine("out", "x.sarif"), root.Path, run.Tool, "check.sarif");

        Assert.Equal(root.Combine("out", "x.sarif"), path);
    }

    [Fact]
    public void ResolveOutputPath_AnAbsoluteOutputIsKept()
    {
        using TempDirectory root = new();
        using TempDirectory elsewhere = new();
        Run run = new();

        string path = SarifReportFile.ResolveOutputPath(elsewhere.Combine("x.sarif"), root.Path, run.Tool, "host.sarif");

        Assert.Equal(elsewhere.Combine("x.sarif"), path);
    }

    [Fact]
    public void ResolveOutputPath_CreatesNothing()
    {
        using TempDirectory root = new();
        Run run = new();

        _ = SarifReportFile.ResolveOutputPath(output: null, root.Path, run.Tool, "check.sarif");

        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
    }

    [Fact]
    public void ResolveOutputPath_ANullArgumentIsRefused()
    {
        Run run = new();

        _ = Assert.Throws<ArgumentNullException>(() => SarifReportFile.ResolveOutputPath(output: null, repositoryRoot: null!, run.Tool, "a"));
        _ = Assert.Throws<ArgumentNullException>(() => SarifReportFile.ResolveOutputPath(output: null, "r", tool: null!, "a"));
        _ = Assert.Throws<ArgumentNullException>(() => SarifReportFile.ResolveOutputPath(output: null, "r", run.Tool, fileName: null!));
    }

    [Fact]
    public void WriteAndReport_WritesTheSarifPrintsTheMarkdownAndEndsWithThePath()
    {
        using TempDirectory root = new();
        Run run = new();
        string output = SarifReportFile.ResolveOutputPath(output: null, root.Path, run.Tool, "check.sarif");

        int exit = SarifReportFile.WriteAndReport(Report(exitCode: 1, CheckStatus.Findings), output, root.Path, run.Tool);

        Assert.Equal(1, exit);
        Assert.Equal("sarif: " + output, run.LastLine);
        Assert.StartsWith(ToolName, run.Stdout.ToString(), StringComparison.Ordinal);
        Assert.Empty(run.Stderr.ToString());
        Assert.Contains(ToolName, File.ReadAllText(output), StringComparison.Ordinal);
        Assert.Contains("1.2.3", File.ReadAllText(output), StringComparison.Ordinal);
    }

    [Fact]
    public void WriteAndReport_ARefusedWriteIsAWorkspaceRefusalWithExitTwo()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts -> {O}");
        Run run = new();
        string root = lab.Resolve("{R}");
        string output = SarifReportFile.ResolveOutputPath(output: null, root, run.Tool, "check.sarif");
        CheckReport report = Report(exitCode: 0, CheckStatus.Clean, new ToolProblem("SY-EARLIER", "an earlier problem"));

        int exit = SarifReportFile.WriteAndReport(report, output, root, run.Tool);

        Assert.Equal(2, exit);
        Assert.StartsWith(ToolName + ": SY-WORKSPACE: ", run.Stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("is a symbolic link", run.Stderr.ToString(), StringComparison.Ordinal);
        string stdout = run.Stdout.ToString();
        Assert.Contains("SY-WORKSPACE", stdout, StringComparison.Ordinal);
        Assert.Contains("SY-EARLIER", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(ToolName + ": clean", stdout, StringComparison.Ordinal);
        Assert.StartsWith("sarif: none (" + TreeWriteMessages.LinkReason, run.LastLine, StringComparison.Ordinal);
        Assert.EndsWith(")", run.LastLine, StringComparison.Ordinal);
        lab.AssertOutsideUntouched();
    }

    // The write answers whether the file landed beside the exit code: a landed error report and a refusal share the
    // exit code 2, and only the landing tells them apart.
    [Theory]
    [InlineData(0, CheckStatus.Clean)]
    [InlineData(1, CheckStatus.Findings)]
    [InlineData(2, CheckStatus.Error)]
    public void Write_ALandedReportAnswersLandedWithTheReportsOwnExitCode(int exitCode, CheckStatus status)
    {
        using TempDirectory root = new();
        Run run = new();
        string output = SarifReportFile.ResolveOutputPath(output: null, root.Path, run.Tool, "check.sarif");

        ReportWriteResult result = SarifReportFile.Write(Report(exitCode, status), output, root.Path, run.Tool);

        Assert.Equal(new ReportWriteResult(exitCode, Landed: true), result);
        Assert.True(File.Exists(output));
        Assert.Equal("sarif: " + output, run.LastLine);
    }

    [Fact]
    public void Write_ARefusedWriteAnswersNotLandedWithExitTwo()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts -> {O}");
        Run run = new();
        string root = lab.Resolve("{R}");
        string output = SarifReportFile.ResolveOutputPath(output: null, root, run.Tool, "check.sarif");

        ReportWriteResult result = SarifReportFile.Write(Report(exitCode: 0), output, root, run.Tool);

        Assert.Equal(new ReportWriteResult(2, Landed: false), result);
        Assert.StartsWith("sarif: none (" + TreeWriteMessages.LinkReason, run.LastLine, StringComparison.Ordinal);
        lab.AssertOutsideUntouched();
    }

    [Fact]
    public void ReportWithoutSarif_PrintsTheReasonAndCreatesNothing()
    {
        using TempDirectory root = new();
        Run run = new();

        int exit = SarifReportFile.ReportWithoutSarif(Report(exitCode: 1, CheckStatus.Findings), root.Path, "because", run.Tool);

        Assert.Equal(1, exit);
        Assert.Equal("sarif: none (because)", run.LastLine);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("relative/out.sarif")]
    public void WriteForUnknownRoot_NoOutputOrARelativeOneWritesNoFile(string? output)
    {
        using TempDirectory start = new();
        Run run = new();

        int exit = SarifReportFile.WriteForUnknownRoot(Report(exitCode: 2, CheckStatus.Error), output, start.Path, run.Tool);

        Assert.Equal(2, exit);
        Assert.Equal("sarif: none (the root of the repository is unknown)", run.LastLine);
        Assert.Equal("the root of the repository is unknown", SarifReportFile.UnknownRootReason);
        Assert.Empty(Directory.EnumerateFileSystemEntries(start.Path));
    }

    [Fact]
    public void WriteForUnknownRoot_OnWindowsADriveRelativeAndARootedPathWithoutADriveAreNotFullyQualified()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "C:foo and \\foo are relative only on Windows");
        using TempDirectory start = new();

        foreach (string output in new[] { "C:foo", @"\foo" })
        {
            Run run = new();

            int exit = SarifReportFile.WriteForUnknownRoot(Report(exitCode: 2, CheckStatus.Error), output, start.Path, run.Tool);

            Assert.Equal(2, exit);
            Assert.Equal("sarif: none (the root of the repository is unknown)", run.LastLine);
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(start.Path));
    }

    [Fact]
    public void WriteForUnknownRoot_AFullyQualifiedOutputIsWritten()
    {
        using TempDirectory start = new();
        Run run = new();
        string output = start.Combine("out", "x.sarif");

        int exit = SarifReportFile.WriteForUnknownRoot(Report(exitCode: 2, CheckStatus.Error), output, start.Path, run.Tool);

        Assert.Equal(2, exit);
        Assert.Equal("sarif: " + output, run.LastLine);
        Assert.True(File.Exists(output));
    }

    [Fact]
    public void WriteForUnknownRoot_AFullyQualifiedOutputThroughALinkInsideTheStartDirectoryIsRefused()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/out -> {O}");
        Run run = new();

        int exit = SarifReportFile.WriteForUnknownRoot(Report(exitCode: 2, CheckStatus.Error), lab.Resolve("{R}/out/x.sarif"), lab.Resolve("{R}"), run.Tool);

        Assert.Equal(2, exit);
        Assert.StartsWith(ToolName + ": SY-WORKSPACE: ", run.Stderr.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("sarif: none (" + TreeWriteMessages.LinkReason, run.LastLine, StringComparison.Ordinal);
        lab.AssertOutsideUntouched();
    }

    [Fact]
    public void WriteAndReport_ReportSectionsGoBetweenTheReportAndTheLastSarifLine()
    {
        using TempDirectory root = new();
        Run run = new();
        string output = SarifReportFile.ResolveOutputPath(output: null, root.Path, run.Tool, "check.sarif");

        int exit = SarifReportFile.WriteAndReport(Report(), output, root.Path, run.Tool, "## Extra section\n\nextra text\n");

        Assert.Equal(0, exit);
        string[] lines = run.Stdout.ToString().TrimEnd().Split('\n', StringSplitOptions.TrimEntries);
        Assert.Equal("sarif: " + output, lines[^1]);
        Assert.Equal("extra text", lines[^2]);
        Assert.Equal("## Extra section", lines[^4]);
        Assert.True(Array.FindIndex(lines, line => line.StartsWith(ToolName, StringComparison.Ordinal)) < lines.Length - 4);
    }

    [Fact]
    public void WriteAndReport_ReportSectionsGoAfterTheErrorReportAndBeforeTheSarifNoneLineOnARefusal()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts -> {O}");
        Run run = new();
        string root = lab.Resolve("{R}");
        string output = SarifReportFile.ResolveOutputPath(output: null, root, run.Tool, "check.sarif");

        int exit = SarifReportFile.WriteAndReport(Report(), output, root, run.Tool, "## Extra section\n\nextra text\n");

        Assert.Equal(2, exit);
        string stdout = run.Stdout.ToString();
        string[] lines = stdout.TrimEnd().Split('\n', StringSplitOptions.TrimEntries);
        Assert.StartsWith("sarif: none (", lines[^1], StringComparison.Ordinal);
        Assert.Equal("extra text", lines[^2]);
        Assert.True(stdout.IndexOf("SY-WORKSPACE", StringComparison.Ordinal) < stdout.IndexOf("## Extra section", StringComparison.Ordinal));
        lab.AssertOutsideUntouched();
    }

    [Fact]
    public void WriteAndReport_WithoutReportSectionsTheLineBeforeTheSarifLineIsTheReportItself()
    {
        using TempDirectory root = new();
        Run withDefault = new();
        Run withEmpty = new();
        string output = SarifReportFile.ResolveOutputPath(output: null, root.Path, withDefault.Tool, "check.sarif");

        _ = SarifReportFile.WriteAndReport(Report(), output, root.Path, withDefault.Tool);
        _ = SarifReportFile.WriteAndReport(Report(), output, root.Path, withEmpty.Tool, string.Empty);

        Assert.Equal(withDefault.Stdout.ToString(), withEmpty.Stdout.ToString());
        Assert.DoesNotContain("extra", withDefault.Stdout.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void WriteAndReport_ANullReportSectionsIsRefused()
    {
        using TempDirectory root = new();
        Run run = new();

        _ = Assert.Throws<ArgumentNullException>(() => SarifReportFile.WriteAndReport(Report(), root.Combine("x.sarif"), root.Path, run.Tool, reportSections: null!));
    }

    [Fact]
    public void ForReadsTheInformationalVersionWithItsMetadataSuffix()
    {
        Run run = new();
        string expected = typeof(SarifReportFile).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        SarifReportTool tool = SarifReportTool.For("sy11a-fake", typeof(SarifReportFile).Assembly, run.Stdout, run.Stderr);

        Assert.Equal("sy11a-fake", tool.Name);
        Assert.Equal(expected, tool.Version);
        Assert.Same(run.Stdout, tool.Stdout);
        Assert.Same(run.Stderr, tool.Stderr);
    }

    [Fact]
    public void ForKeepsThePlusMetadataOfAnAssemblyWithAKnownVersion()
    {
        Run run = new();
        AssemblyName name = new("Sy11a.Fake.Versioned");
        AssemblyBuilder builder = AssemblyBuilder.DefineDynamicAssembly(name, AssemblyBuilderAccess.Run, [
            new CustomAttributeBuilder(
                typeof(AssemblyInformationalVersionAttribute).GetConstructor([typeof(string)])!,
                ["4.5.6-rc.1+abc1234"]),
        ]);

        SarifReportTool tool = SarifReportTool.For("sy11a-fake", builder, run.Stdout, run.Stderr);

        Assert.Equal("4.5.6-rc.1+abc1234", tool.Version);
    }

    [Fact]
    public void ForFallsBackToTheAssemblyVersionWithoutAnInformationalVersion()
    {
        Run run = new();
        AssemblyName name = new("Sy11a.Fake.Plain") { Version = new Version(7, 8, 9, 0) };
        AssemblyBuilder builder = AssemblyBuilder.DefineDynamicAssembly(name, AssemblyBuilderAccess.Run);

        SarifReportTool tool = SarifReportTool.For("sy11a-fake", builder, run.Stdout, run.Stderr);

        Assert.Equal("7.8.9.0", tool.Version);
    }

    [Fact]
    public void ForRefusesNullArguments()
    {
        Run run = new();
        Assembly assembly = typeof(SarifReportFile).Assembly;

        _ = Assert.Throws<ArgumentNullException>(() => SarifReportTool.For(null!, assembly, run.Stdout, run.Stderr));
        _ = Assert.Throws<ArgumentNullException>(() => SarifReportTool.For("n", null!, run.Stdout, run.Stderr));
        _ = Assert.Throws<ArgumentNullException>(() => SarifReportTool.For("n", assembly, null!, run.Stderr));
        _ = Assert.Throws<ArgumentNullException>(() => SarifReportTool.For("n", assembly, run.Stdout, null!));
    }
}
