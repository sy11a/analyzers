using Sy11a.Gate;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// With the dotnet audit source the only audited ways to run the compiler are <c>csc</c> / <c>csc.exe</c> from the audited SDK's Roslyn
/// directly, or <c>dotnet exec csc.dll</c> with the audited dotnet. The cases drive <see cref="CompilerChecks.CheckAll"/> with a recorded
/// Csc command line; all paths are made up and nothing is read from disk.
/// </summary>
public sealed class CompilerChecksDotnetInvocationTests
{
    private const string NetCoreRoot = "/net";
    private const string Roslyn = "/net/sdk/10.0.100/Roslyn";
    private const string TaskAssembly = Roslyn + "/Microsoft.Build.Tasks.CodeAnalysis.dll";
    private const string CscPath = Roslyn + "/bincore/csc";
    private const string CscDll = CscPath + ".dll";
    private const string Dotnet = NetCoreRoot + "/dotnet";
    private const string RunDir = "/run";
    private const string Repo = "/repo";
    private const string ProjectFile = "/repo/App/App.csproj";
    private const string NotInvoked = "Csc was not invoked from the audited SDK's Roslyn";

    private static List<string> Check(string commandLine, string taskAssembly = TaskAssembly, string? sdkVersion = "10.0.100", string netCoreRoot = NetCoreRoot)
    {
        string sarif = RunDir + "/" + Guid.NewGuid().ToString("D") + ".sarif";
        CompiledProject project = new("App", "net10.0", sarif, ProjectFile);
        BuildEvidence evidence = Record([Project(ProjectFile, "net10.0", [Csc(taskAssembly, commandLine, Parameter("ErrorLog", sarif + ",version=2.1"))])]);
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups = [];
        List<ToolProblem> problems = [];

        CompilerChecks.CheckAll(
            new TrustRoots("/packages", netCoreRoot, sdkVersion, Repo), evidence, [project], groups, Repo, RunDir, problems);

        Assert.Empty(problems);
        return [.. groups.Values.Select(g => g.Message)];
    }

    [Theory]
    [InlineData(CscPath + " /noconfig")]
    [InlineData(CscPath + ".exe /noconfig")]
    [InlineData(Dotnet + " exec " + CscDll + " /noconfig")]
    [InlineData(Dotnet + ".exe exec " + CscDll + " /noconfig")]
    [InlineData("\"" + Dotnet + "\" exec \"" + CscDll + "\" /noconfig")]
    public void TheAuditedInvocations_AreClean(string commandLine)
        => Assert.Empty(Check(commandLine));

    [Theory]
    [InlineData(CscDll + " /noconfig")]
    [InlineData(CscPath + "x /noconfig")]
    [InlineData(Dotnet + " exec " + CscPath + " /noconfig")]
    [InlineData(Dotnet + " build " + CscDll + " /noconfig")]
    [InlineData(Dotnet + " " + CscDll + " /noconfig")]
    [InlineData(Dotnet + " exec")]
    [InlineData("/other/dotnet exec " + CscDll + " /noconfig")]
    [InlineData(Dotnet + " exec /evil/csc.dll /noconfig")]
    [InlineData("/evil/csc /noconfig")]
    [InlineData("/evil" + CscPath + " /noconfig")]
    public void AnyOtherInvocation_IsOneBuildPropFindingNamingTheFirstToken(string commandLine)
    {
        string message = Assert.Single(Check(commandLine));

        Assert.StartsWith(NotInvoked, message, StringComparison.Ordinal);
        Assert.Contains($"the first token is '{commandLine.Split(' ')[0].Trim('"')}'", message, StringComparison.Ordinal);
        Assert.Contains($"'{CscPath}', '{CscPath}.exe', or '{Dotnet} exec <csc.dll>'", message, StringComparison.Ordinal);
    }

    [Fact]
    public void AuditedCompilerSpelledWithDotSegments_IsAFindingNamingTheSegment()
    {
        string message = Assert.Single(Check(Roslyn + "/bincore/../bincore/csc /noconfig"));

        Assert.StartsWith(NotInvoked, message, StringComparison.Ordinal);
        Assert.Contains("contains a '.' or '..' segment", message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACompilerThatIsAuditedWithATaskAssemblyThatIsNot_IsOnlyATaskAssemblyFinding()
    {
        List<string> messages = Check(CscPath + " /noconfig", taskAssembly: "/evil/Microsoft.Build.Tasks.CodeAnalysis.dll");

        string message = Assert.Single(messages);
        Assert.Contains("Csc task assembly should be", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, NetCoreRoot)]
    [InlineData("", NetCoreRoot)]
    [InlineData("10.0.100", "")]
    public void WithoutAnSdkVersionOrNetCoreRoot_TheDotnetPinIsLeftToTheTrustLayer(string? sdkVersion, string netCoreRoot)
        => Assert.Empty(Check("/evil/csc /noconfig", sdkVersion: sdkVersion, netCoreRoot: netCoreRoot));
}
