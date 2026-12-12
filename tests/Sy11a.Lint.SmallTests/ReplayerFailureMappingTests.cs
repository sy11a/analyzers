using System.Reflection;
using System.Reflection.Emit;
using Sy11a.Gate;
using Sy11a.Gate.MsbuildEvidence;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Every binlog replay failure becomes a SY-BUILDLOG problem whose message names the cause (#452 item 2, #467 item 4). The mapping
/// is pure (exception in, problem out) and private to the replay, so it is reached by reflection; no MSBuild is loaded.
/// </summary>
public sealed class ReplayerFailureMappingTests
{
    private const string Binlog = "/run/msbuild-x.binlog";

    private static ToolProblem Map(Exception exception, string binlogPath = Binlog)
    {
        MethodInfo method = typeof(Replayer).GetMethod("MapToProblem", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(method);
        ToolProblem problem = (ToolProblem)method.Invoke(null, [exception, binlogPath])!;
        Assert.Equal("SY-BUILDLOG", problem.Id);
        Assert.Equal(Replayer.ProblemId, problem.Id);
        Assert.StartsWith("SY-BUILDLOG: ", problem.Message, StringComparison.Ordinal);
        return problem;
    }

    private static void AssertMessage(ToolProblem problem, string cause, string detail)
    {
        Assert.Contains(cause, problem.Message, StringComparison.Ordinal);
        Assert.Contains(detail, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFormatTooNewBinlog_NamesTheUpgradeKnobsAndTheBinlog()
    {
        ToolProblem problem = Map(new BinlogFormatTooNewException("version 99", new NotSupportedException("version 99")));

        AssertMessage(problem, "binlog format is newer than this reader (version 99)", "update the .NET SDK and sy11a-lint");
        Assert.Contains(Binlog, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASetupRefusal_KeepsTheSetupMessageAsIs()
    {
        ToolProblem problem = Map(new BinlogReplaySetupException("no SDK under /d"));

        Assert.Equal("SY-BUILDLOG: no SDK under /d", problem.Message);
    }

    [Fact]
    public void AFileLoadException_IsAnSdkLoadFailureNotABinlogReadFailure()
    {
        ToolProblem problem = Map(new FileLoadException("Microsoft.Build refused"));

        AssertMessage(problem, "could not load MSBuild from the SDK", "Microsoft.Build refused");
        Assert.DoesNotContain("could not read binlog", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingFileThatIsNotTheBinlog_IsAnSdkLoadFailure()
    {
        ToolProblem problem = Map(new FileNotFoundException("assembly missing", "/d/sdk/10.0.100/Microsoft.Build.dll"));

        AssertMessage(problem, "could not load MSBuild from the SDK", "assembly missing");
    }

    [Theory]
    [InlineData(Binlog)]
    [InlineData("/run/sub/../msbuild-x.binlog")]
    [InlineData("/run/./msbuild-x.binlog")]
    public void AMissingFileThatIsTheBinlogItself_IsABinlogReadFailure(string missing)
    {
        ToolProblem problem = Map(new FileNotFoundException("binlog gone", missing));

        AssertMessage(problem, $"could not read binlog at {Binlog}", "binlog gone");
        Assert.DoesNotContain("could not load MSBuild", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AMissingFileWithNoFileName_IsABinlogReadFailure(string? fileName)
    {
        ToolProblem problem = Map(new FileNotFoundException("unnamed", fileName));

        AssertMessage(problem, $"could not read binlog at {Binlog}", "unnamed");
    }

    [Fact]
    public void AnEndOfStream_SaysTheBinlogEndedUnexpectedly()
        => AssertMessage(Map(new EndOfStreamException("short read")), $"binlog at {Binlog} ended unexpectedly", "short read");

    [Fact]
    public void AnyOtherIOException_IsABinlogReadFailure()
        => AssertMessage(Map(new IOException("disk gone")), $"could not read binlog at {Binlog}", "disk gone");

    [Fact]
    public void InvalidData_SaysTheBinlogIsCorrupt()
        => AssertMessage(Map(new InvalidDataException("bad gzip")), $"binlog at {Binlog} is corrupt", "bad gzip");

    [Fact]
    public void AFormatException_SaysTheBinlogIsCorrupt()
        => AssertMessage(Map(new FormatException("bad record")), $"binlog at {Binlog} is corrupt", "bad record");

    [Fact]
    public void AnArgumentException_IsABinlogReadFailure()
        => AssertMessage(Map(Create<ArgumentException>("bad kind")), $"could not read binlog at {Binlog}", "bad kind");

    [Fact]
    public void AnArgumentOutOfRangeException_TakesTheArgumentArm()
        => AssertMessage(Map(Create<ArgumentOutOfRangeException>("kind", "out of range")), $"could not read binlog at {Binlog}", "out of range");

    [Fact]
    public void AnInvalidOperation_IsAReplayFailure()
        => AssertMessage(Map(new InvalidOperationException("already loaded")), "binlog replay failed", "already loaded");

    [Fact]
    public void AnUnauthorizedAccess_SaysTheBinlogCouldNotBeOpened()
        => AssertMessage(Map(new UnauthorizedAccessException("denied")), $"could not open binlog at {Binlog}", "denied");

    [Fact]
    public void MSBuildsLoggerException_IsMatchedByTypeNameAsALoggerError()
    {
        ToolProblem problem = Map(MsBuildLoggerException());

        Assert.StartsWith("SY-BUILDLOG: MSBuild logger error during binlog replay: ", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnExceptionThatOnlySharesTheLoggerExceptionName_IsTheGeneralReplayFailure()
    {
        ToolProblem problem = Map(new LoggerException("not MSBuild's"));

        AssertMessage(problem, "binlog replay failed", "not MSBuild's");
        Assert.DoesNotContain("MSBuild logger error", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(NotSupportedException))]
    [InlineData(typeof(PlatformNotSupportedException))]
    [InlineData(typeof(Exception))]
    public void AnyOtherException_IsTheGeneralReplayFailure(Type type)
    {
        Exception exception = (Exception)Activator.CreateInstance(type, "something else")!;

        ToolProblem problem = Map(exception);

        Assert.Equal("SY-BUILDLOG: binlog replay failed: something else", problem.Message);
    }

    private static Exception Create<T>(params object[] arguments)
        where T : Exception
        => (Exception)Activator.CreateInstance(typeof(T), arguments)!;

    /// <summary>
    /// An exception whose full type name is MSBuild's Microsoft.Build.Framework.LoggerException, which the replay matches by name
    /// only. It is emitted at run time, so this test process never loads Microsoft.Build.Framework.
    /// </summary>
    private static Exception MsBuildLoggerException()
    {
        AssemblyBuilder assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("FakeMsBuildFramework"), AssemblyBuilderAccess.Run);
        ModuleBuilder module = assembly.DefineDynamicModule("FakeMsBuildFramework");
        TypeBuilder type = module.DefineType("Microsoft.Build.Framework.LoggerException", TypeAttributes.Public | TypeAttributes.Sealed, typeof(Exception));
        _ = type.DefineDefaultConstructor(MethodAttributes.Public);
        return (Exception)Activator.CreateInstance(type.CreateType())!;
    }

    /// <summary>
    /// Same simple name as MSBuild's logger exception, different namespace.
    /// </summary>
    private sealed class LoggerException(string message) : Exception(message);
}
