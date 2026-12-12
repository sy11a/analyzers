using System.Diagnostics;

namespace Sy11a.Lint.Tests;

/// <summary>
/// One real binlog for the class, written by a <c>dotnet build -bl</c> of a tiny project. The replay deletes the binlog it is given, so
/// every test works on its own copy.
/// </summary>
public sealed class RealBinlogFixture : IAsyncLifetime
{
    private const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <OutputType>Library</OutputType>
            <ImplicitUsings>disable</ImplicitUsings>
            <Nullable>enable</Nullable>
          </PropertyGroup>
        </Project>
        """;

    private const string Source = """
        namespace Fixture;

        public static class Greeter
        {
            public static string Greet(string name) => "hello " + name;
        }
        """;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sy11a-lint-binlog-" + Guid.NewGuid().ToString("N"));

    private string MasterBinlog => Path.Combine(_directory, "master.binlog");

    /// <summary>
    /// The <c>dotnet</c> this test process runs on: its install root holds the SDK the locator registers.
    /// </summary>
    public static string TrustedDotnet
    {
        get
        {
            string runtime = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();
            string installRoot = Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."));
            string dotnet = Path.Combine(installRoot, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
            FileSystemInfo? target = new FileInfo(dotnet).ResolveLinkTarget(returnFinalTarget: true);
            return target is null ? dotnet : target.FullName;
        }
    }

    public async ValueTask InitializeAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string projectDir = Path.Combine(_directory, "proj");
        _ = Directory.CreateDirectory(projectDir);
        string project = Path.Combine(projectDir, "Fixture.csproj");
        await File.WriteAllTextAsync(project, Project, ct);
        await File.WriteAllTextAsync(Path.Combine(projectDir, "Greeter.cs"), Source, ct);

        // The locator of an earlier test in this process may have pointed MSBUILD_EXE_PATH, MSBuildExtensionsPath and
        // MSBuildSDKsPath at the SDK; the child environment drops every MSBUILD* variable, so the child picks its own.
        ProcessStartInfo startInfo = ChildProcess.BinlogBuildStartInfo(TrustedDotnet, project, MasterBinlog, []);
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(
            startInfo, "dotnet " + string.Join(' ', startInfo.ArgumentList), TierTimeout.CommandBound, ct);
        Assert.True(exitCode is 0, output + error);
        Assert.True(File.Exists(MasterBinlog), "the build wrote no binlog");
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// A fresh copy of the real binlog at <paramref name="destination"/>.
    /// </summary>
    public void CopyTo(string destination) => File.Copy(MasterBinlog, destination);
}
