using System.Runtime.Versioning;
using Sy11a.Gate.Affected;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1481 review MAJOR: the unsandboxed graph read (<see cref="ProjectGraphReader"/>'s overload without a sandbox) runs
/// repository MSBuild code on the host, so its child's fd 0 must be a pipe of its own that ends at once, never the test
/// host's stdin. A shell script stands in for <c>dotnet</c>: it runs the shared fd 0 probe (<see cref="StandardInputProbe"/>)
/// and exits 3, which the read answers as its msbuild-failed <see cref="AffectedException"/> (no graph needed). On the parent
/// of the fix (a2b66e3c5) the read built its own start info without a redirected stdin, the child held the host's fd 0, and
/// the row fails; a redirect without the close fails the bounded read (exit 124).
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ProjectGraphReaderStandardInputTests : IDisposable
{
    private readonly string _directory = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-graph-stdin-").FullName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task TheUnsandboxedRead_GivesMsbuildAnEmptyStandardInputOfItsOwnAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the fd 0 probe reads /proc");
        StandardInputProbe probe = new(_directory);
        string dotnet = Path.Combine(_directory, "dotnet");
        await File.WriteAllTextAsync(dotnet, "#!/bin/sh\n" + probe.Script + "exit 3\n", Token);
        File.SetUnixFileMode(dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        AffectedException failure = await Assert.ThrowsAsync<AffectedException>(async () =>
            await ProjectGraphReader.RunAsync(
                    Path.Combine(_directory, "App.csproj"),
                    Path.Combine(_directory, "run"),
                    Path.Combine(_directory, "lint.targets"),
                    _directory,
                    dotnet,
                    Token)
                .WaitAsync(TimeSpan.FromSeconds(60), TimeProvider.System, Token));

        Assert.Contains("dotnet msbuild failed (exit 3)", failure.Message, StringComparison.Ordinal);
        await probe.AssertEmptyPipeOfItsOwnAsync(Token);
    }
}
