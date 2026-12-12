using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

public sealed class BuildLoggerCommandLineTests
{
    private const string CodeAnalysisDll = "/sdk/Roslyn/bincore/Microsoft.Build.Tasks.CodeAnalysis.dll";

    [Theory]
    [InlineData("/usr/share/dotnet/csc a.cs", "/usr/share/dotnet/csc")]
    [InlineData("C:/sdk/CSC.EXE a.cs", "C:/sdk/CSC.EXE")]
    [InlineData("dotnet exec /sdk/Roslyn/bincore/csc.dll a.cs", "dotnet")]
    [InlineData("DOTNET.EXE EXEC csc.dll a.cs", "DOTNET.EXE")]
    [InlineData("\"/opt/my tools/csc\" /nologo", "/opt/my tools/csc")]
    [InlineData("'/opt/my tools/csc.dll' /nologo", "/opt/my tools/csc.dll")]
    public void CompilerCommandLine_OutsideARecordedCsc_FailsClosed_NamingTheFirstToken(string commandLine, string firstToken)
    {
        using LoggerHarness harness = new();
        BuildEventContext context = harness.StartTask("Exec");

        harness.Raise(MsBuildEvents.CommandLine(commandLine, "Exec"), context);
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(
            [$"command line is a compiler invocation but the task is not a recorded Csc task (first token '{firstToken}') (project '/work/App/App.csproj')"],
            record.LoggerErrors);
    }

    [Fact]
    public void CompilerCommandLine_WithoutContext_FailsClosed_WithoutProjectInfo()
    {
        using LoggerHarness harness = new();

        harness.Raise(MsBuildEvents.CommandLine("csc a.cs", "Exec"), context: null);

        Assert.Equal(
            ["command line is a compiler invocation but the task is not a recorded Csc task (first token 'csc')"],
            harness.ShutdownAndRead().LoggerErrors);
    }

    [Fact]
    public void CompilerCommandLine_InAnUnknownContext_NamesTheContextId()
    {
        using LoggerHarness harness = new();

        harness.Raise(MsBuildEvents.CommandLine("csc a.cs", "Exec"), MsBuildEvents.Context(projectContextId: 12));

        Assert.Equal(
            ["command line is a compiler invocation but the task is not a recorded Csc task (first token 'csc') (project context id 12)"],
            harness.ShutdownAndRead().LoggerErrors);
    }

    [Theory]
    [InlineData("dotnet build a.csproj")]
    [InlineData("dotnet exec tool.dll")]
    [InlineData("dotnet exec")]
    [InlineData("cmd /c csc a.cs")]
    [InlineData("mycsc a.cs")]
    public void NonCompilerCommandLine_OfAnotherTask_IsRecordedAsGiven_WithoutError(string commandLine)
    {
        using LoggerHarness harness = new();
        BuildEventContext context = harness.StartTask("GenerateMSBuildEditorConfigFileCore", "/sdk/Other.dll");

        harness.Raise(MsBuildEvents.CommandLine(commandLine, "GenerateMSBuildEditorConfigFileCore"), context);
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(commandLine, Assert.Single(Assert.Single(record.Projects).Tasks).CommandLine);
        Assert.Empty(record.LoggerErrors);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \t ")]
    public void EmptyOrBlankCommandLine_IsNotACompilerInvocation(string commandLine)
    {
        using LoggerHarness harness = new();
        BuildEventContext context = harness.StartTask("GenerateMSBuildEditorConfigFileCore", "/sdk/Other.dll");

        harness.Raise(MsBuildEvents.CommandLine(commandLine, "GenerateMSBuildEditorConfigFileCore"), context);
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(commandLine, Assert.Single(Assert.Single(record.Projects).Tasks).CommandLine);
        Assert.Empty(record.LoggerErrors);
    }

    [Fact]
    public void BlankCommandLine_WithoutATask_IsIgnored()
    {
        using LoggerHarness harness = new();

        harness.Raise(MsBuildEvents.CommandLine("  ", "Exec"), MsBuildEvents.Context(projectContextId: 3));

        Assert.Empty(harness.ShutdownAndRead().LoggerErrors);
    }

    [Theory]
    [InlineData("csc a.cs")]
    [InlineData("dotnet exec /sdk/csc.dll a.cs")]
    public void CompilerCommandLine_OfARecordedCsc_IsRecorded_AndTheFirstOneWins(string commandLine)
    {
        using LoggerHarness harness = new();
        BuildEventContext context = harness.StartTask("Csc", CodeAnalysisDll);

        harness.Raise(MsBuildEvents.CommandLine(commandLine, "Csc"), context);
        harness.Raise(MsBuildEvents.CommandLine("csc second.cs", "Csc"), context);
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(commandLine, Assert.Single(Assert.Single(record.Projects).Tasks).CommandLine);
        Assert.Empty(record.LoggerErrors);
    }

    [Fact]
    public void CompilerCommandLine_OfARejectedTask_AddsNoSecondError()
    {
        using LoggerHarness harness = new();
        BuildEventContext context = harness.StartTask("MyCsc", CodeAnalysisDll);

        harness.Raise(MsBuildEvents.CommandLine("csc a.cs", "MyCsc"), context);
        BuildEvidence record = harness.ShutdownAndRead();

        _ = Assert.Single(record.LoggerErrors);
        Assert.StartsWith("task 'MyCsc'", record.LoggerErrors[0], StringComparison.Ordinal);
    }
}
