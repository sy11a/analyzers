using System.Runtime.Versioning;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The environment of the child <c>dotnet nuget verify</c>: the allowlisted one, without the interpreter class (#1042).
/// The fake dotnet is a shell script that writes its environment next to itself, so the class is for Unix hosts.
/// </summary>
[UnsupportedOSPlatform("windows")]
[Collection(GateEnvironmentTests.SerialName)]
public sealed class NuGetSignatureVerifyEnvironmentTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-verify-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task TheVerifyChild_DoesNotInheritTheInterpreterClassAsync()
    {
        using InterpreterClassProbe probe = new();
        string dotnet = FakeDotnets.Install(_directory, "env > \"${0%/*}/seen\"\nexit 0");

        NuGetSignatureVerify.VerifyOutcome outcome = await NuGetSignatureVerify.RunAsync(
            _directory, dotnet, Path.Combine(_directory, "package.nupkg"), Path.Combine(_directory, "nuget.config"), TestContext.Current.CancellationToken);

        Assert.True(outcome.Succeeded, outcome.Detail);
        string[] lines = await File.ReadAllLinesAsync(Path.Combine(_directory, "seen"), TestContext.Current.CancellationToken);
        string[] names = [.. lines.Select(line => line.Split('=', 2)[0])];
        Assert.Contains("DOTNET_CLI_UI_LANGUAGE", names, StringComparer.Ordinal);
        Assert.Empty(InterpreterClassProbe.Leaked(names));
    }
}
