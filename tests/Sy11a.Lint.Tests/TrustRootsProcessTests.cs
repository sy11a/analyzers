using System.Reflection;
using System.Runtime.Versioning;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The trust queries: the trusted dotnet is the one running the lint, a failing or silent dotnet is a trust failure.
/// The fake dotnet is a shell script, so the class is for Unix hosts.
/// </summary>
[UnsupportedOSPlatform("windows")]
[Collection(GateEnvironmentTests.SerialName)]
public sealed class TrustRootsProcessTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-trust-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string FakeDotnet(string body) => FakeDotnets.Install(_directory, body);

    [Fact]
    public void MissingTrustedDotnet_IsATrustFailure()
    {
        TrustFailureException ex = Assert.Throws<TrustFailureException>(() => TrustRoots.ResolveTrustedDotnetPath(_directory));

        Assert.Contains("trusted dotnet is missing", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NetCoreRootWithADotDotSegment_IsATrustFailure()
    {
        TrustFailureException ex = Assert.Throws<TrustFailureException>(() => TrustRoots.ResolveTrustedDotnetPath(_directory + "/../elsewhere"));

        Assert.Contains("'.' or '..' segment", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NetCoreRootWithABackslash_IsATrustFailureNamingTheBackslashReason()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string root = _directory + "\\elsewhere";

        TrustFailureException ex = Assert.Throws<TrustFailureException>(() => TrustRoots.ResolveTrustedDotnetPath(root));

        Assert.Equal($"the .NET root {root} contains '\\', which is not a path separator on this platform; the install is not usable", ex.Message);
    }

    [Theory]
    [InlineData("/x/../y", "contains a '.' or '..' segment")]
    [InlineData("/x\\y", "contains '\\', which is not a path separator on this platform")]
    public void AnUntrustedPackagesRootValue_IsATrustFailureNamingTheValueAndTheReason(string value, string reason)
    {
        Assert.SkipWhen(value.Contains('\\', StringComparison.Ordinal) && OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        MethodInfo validate = typeof(TrustRoots).GetMethod("ValidateRoot", BindingFlags.NonPublic | BindingFlags.Static)!;

        TargetInvocationException wrapped = Assert.Throws<TargetInvocationException>(() => validate.Invoke(null, [value, "NUGET_PACKAGES", _directory]));

        TrustFailureException ex = Assert.IsType<TrustFailureException>(wrapped.InnerException);
        Assert.Equal($"NUGET_PACKAGES '{value}' {reason}; the value is not a usable root", ex.Message);
    }

    [Fact]
    public void ExistingTrustedDotnet_IsReturnedAsThePath()
    {
        string dotnet = FakeDotnet("exit 0");

        Assert.Equal(dotnet, TrustRoots.ResolveTrustedDotnetPath(_directory), StringComparer.Ordinal);
    }

    [Fact]
    public async Task FailingDotnetVersion_IsATrustFailureNamingTheExitCodeAsync()
    {
        string dotnet = FakeDotnet("echo boom >&2\nexit 3");

        TrustFailureException ex = await Assert.ThrowsAsync<TrustFailureException>(
            async () => await TrustRoots.RunDotnetSingleAsync(_directory, dotnet, TestContext.Current.CancellationToken, "--version"));

        Assert.Contains("exited 3", ex.Message, StringComparison.Ordinal);
        Assert.Contains("boom", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DotnetThatPrintsAVersion_IsReadAsItsFirstLineAsync()
    {
        string dotnet = FakeDotnet("echo 10.0.106");

        string version = await TrustRoots.RunDotnetSingleAsync(_directory, dotnet, TestContext.Current.CancellationToken, "--version");

        Assert.Equal("10.0.106", version, StringComparer.Ordinal);
    }

    [Fact]
    public async Task UnstartableDotnet_IsATrustFailureAsync()
    {
        string notExecutable = Path.Combine(_directory, "dotnet");
        await File.WriteAllTextAsync(notExecutable, "x", TestContext.Current.CancellationToken);

        _ = await Assert.ThrowsAsync<TrustFailureException>(
            async () => await TrustRoots.RunDotnetSingleAsync(_directory, notExecutable, TestContext.Current.CancellationToken, "--version"));
    }

    [Fact]
    public async Task TrustQuery_RunsWithTheAllowlistedEnvironmentAsync()
    {
        string? before = Environment.GetEnvironmentVariable("SY11A_TEST_TRUST");
        Environment.SetEnvironmentVariable(variable: "SY11A_TEST_TRUST", value: "leak");
        try
        {
            string dotnet = FakeDotnet("echo \"leak=$SY11A_TEST_TRUST\"\necho \"path=$PATH\"");

            string[] lines = await TrustRoots.RunDotnetAsync(_directory, unsetEnv: null, dotnet, TestContext.Current.CancellationToken);

            Assert.Equal("leak=", lines[0].TrimEnd(), StringComparer.Ordinal);
            Assert.Equal($"path={_directory}:/usr/bin:/bin", lines[1].TrimEnd(), StringComparer.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable: "SY11A_TEST_TRUST", value: before);
        }
    }

    // NUGET_PACKAGES is the variable production unsets (the user-level packages root query) and an allowlisted one, so the
    // child keeps the host's value unless the query unsets it. Not HOME: #1317 refuses a child without a home.
    [Fact]
    public async Task TrustQuery_CanUnsetAnAllowlistedVariableForTheChildAsync()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HOME")), "HOME is not set on this host, so the trust layer refuses every child.");
        string? before = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        string packages = Path.Combine(_directory, "packages");
        Environment.SetEnvironmentVariable(variable: "NUGET_PACKAGES", value: packages);
        try
        {
            string dotnet = FakeDotnet("echo \"packages=$NUGET_PACKAGES\"");

            string[] kept = await TrustRoots.RunDotnetAsync(_directory, unsetEnv: null, dotnet, TestContext.Current.CancellationToken);
            string[] unset = await TrustRoots.RunDotnetAsync(_directory, unsetEnv: "NUGET_PACKAGES", dotnet, TestContext.Current.CancellationToken);

            Assert.Equal("packages=" + packages, kept[0].TrimEnd(), StringComparer.Ordinal);
            Assert.Equal("packages=", unset[0].TrimEnd(), StringComparer.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable: "NUGET_PACKAGES", value: before);
        }
    }

    [Fact]
    public async Task TrustQuery_DoesNotPassTheInterpreterClassToTheChildAsync()
    {
        using InterpreterClassProbe probe = new();
        string dotnet = FakeDotnet("env");

        string[] lines = await TrustRoots.RunDotnetAsync(_directory, unsetEnv: null, dotnet, TestContext.Current.CancellationToken);

        string[] names = [.. lines.Select(line => line.Split('=', 2)[0])];
        Assert.Contains("PATH", names, StringComparer.Ordinal);
        Assert.Empty(InterpreterClassProbe.Leaked(names));
    }
}
