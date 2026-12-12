using System.Runtime.Versioning;
using Sy11a.Gate.Affected;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1369 S4-2a: the sandboxed graph read (<see cref="ProjectGraphReader"/>'s overload with a sandbox) takes another tool's
/// listing target, run-dir property and child environment, and keeps the lint's when they are not given. A real bwrap runs a
/// recording fake dotnet: it writes its arguments, one per line, and the two NuGet variables of
/// <see cref="ToolLoadRun.PackagesEnvironment"/> into files beside it and exits 3, which the read answers as its msbuild-failed
/// <see cref="AffectedException"/> (no graph needed). Linux only; the row skips on a host without a trusted, working bwrap.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ProjectGraphReaderSandboxedTargetTests : IDisposable
{
    private const UnixFileMode Executable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const string RecordingScript =
        "#!/bin/sh\n"
        + "printf '%s\\n' \"$@\" > \"${0%/*}/argv.log\"\n"
        + "printf '%s\\n' \"${NUGET_PACKAGES-unset}\" \"${NUGET_FALLBACK_PACKAGES-unset}\" > \"${0%/*}/env.log\"\n"
        + "exit 3\n";

    private readonly string _directory = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-graph-target-").FullName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => PlantedGit.RemoveQuietly(_directory);

    // #1369 S4-2a: given names, `-t:<targetName>` and `-p:<runDirProperty>=<runDir>` and the given environment (the run folder,
    // then the host root) reach the child; not given, the read keeps `Sy11aLintListReferences` and `Sy11aLintRunDir` and adds
    // no environment of its own. Vacuity: the named row does not compile on c17649e6c (the sandboxed overload has no
    // targetName, runDirProperty or environment parameter, and ToolLoadRun is missing).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSandboxedRead_PassesTheGivenTargetRunDirPropertyAndEnvironment_AndKeepsTheLintsByDefaultAsync(bool named)
    {
        string bubblewrap = await ToolPlanFixture.BubblewrapOrSkipAsync(_directory, Token);
        string dotnet = Path.Combine(_directory, "dotnet");
        await File.WriteAllTextAsync(dotnet, RecordingScript, Token);
        File.SetUnixFileMode(dotnet, Executable);
        string project = Path.Combine(_directory, "App.csproj");
        string runDir = Path.Combine(_directory, "run");
        string targets = Path.Combine(_directory, "tool.targets");
        ToolPackages packages = new(Path.Combine(_directory, "run-packages"), Path.Combine(_directory, "host-packages"));
        // The fixture folder is the working directory and bound writable (a working directory under the tmpfs over /tmp
        // needs a bind of the plan, #1473); the fake writes its records there.
        BuildSandbox sandbox = new(ReadOnlyPaths: [], WritablePaths: [_directory], bubblewrap);

        AffectedException failure = await Assert.ThrowsAsync<AffectedException>(async () => _ = named
            ? await ProjectGraphReader.RunAsync(project, runDir, targets, _directory, dotnet, sandbox, Token, "Sy11aTestListReferences", "Sy11aTestRunDir", ToolLoadRun.PackagesEnvironment(packages))
            : await ProjectGraphReader.RunAsync(project, runDir, targets, _directory, dotnet, sandbox, Token));

        Assert.Contains("dotnet msbuild failed (exit 3)", failure.Message, StringComparison.Ordinal);
        string[] arguments = await File.ReadAllLinesAsync(Path.Combine(_directory, "argv.log"), Token);
        string[] variables = await File.ReadAllLinesAsync(Path.Combine(_directory, "env.log"), Token);
        string tool = named ? "Sy11aTest" : "Sy11aLint";
        string[] head = ["msbuild", project, "-t:" + tool + "ListReferences"];
        Assert.Equal(head, arguments.Take(3), StringComparer.Ordinal);
        Assert.Contains("-p:" + tool + "RunDir=" + runDir, arguments, StringComparer.Ordinal);
        Assert.DoesNotContain(arguments, argument => argument.Contains(named ? "Sy11aLint" : "Sy11aTest", StringComparison.Ordinal));
        if (named)
        {
            string[] expected = [packages.RunFolder, packages.HostRoot];
            Assert.Equal(expected, variables, StringComparer.Ordinal);
            return;
        }

        // NUGET_PACKAGES is on the gate's allowlist, so the host's own value may pass; the read adds neither of the row's.
        Assert.DoesNotContain(packages.RunFolder, variables, StringComparer.Ordinal);
        Assert.DoesNotContain(packages.HostRoot, variables, StringComparer.Ordinal);
    }
}
