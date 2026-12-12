using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Build.Locator;
using Sy11a.Arch.Cli;
using Sy11a.Arch.Cli.Load.Child;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Tests;

namespace Sy11a.Arch.Tests;

/// <summary>
/// MSBuild registered once in this test process, for the rows that run the tool's own code on real project files
/// (<c>ProjectReferenceReader</c>, the load child's workspace load). The one registration is the load child's own: the first
/// in-process run of the <c>__load</c> command (<see cref="LoadChildCommand"/>) over a restored two-project fixture registers
/// MSBuild through <c>ChildMSBuild</c>, loads the fixture and writes its result, as the sandboxed child does; MSBuildLocator
/// registers once per process, so every later row only waits for that run. The fixture outlives the run (the rows read its
/// result and its sources) and is removed when the process exits.
/// </summary>
internal static class InProcessMsBuild
{
    private static readonly SemaphoreSlim _gate = new(1, 1);

    private static TempDirectory? _fixture;

    private static InProcessLoadChildRun? _firstRun;

    // Read only after RegisterAsync: a method that touches Microsoft.Build must not be JIT-compiled before the registration.
    public static bool Registered => MSBuildLocator.IsRegistered;

    /// <summary>
    /// The first in-process run of the load child in this process (made on the first call; every later call waits for it).
    /// </summary>
    public static async Task<InProcessLoadChildRun> FirstRunAsync()
    {
        await _gate.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            _firstRun ??= await RunFirstLoadAsync();
            return _firstRun;
        }
        finally
        {
            _ = _gate.Release();
        }
    }

    public static async Task RegisterAsync()
    {
        InProcessLoadChildRun run = await FirstRunAsync();
        Assert.True(MSBuildLocator.IsRegistered, "the load child did not register MSBuild: " + run.Describe());
    }

    private static async Task<InProcessLoadChildRun> RunFirstLoadAsync()
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("the in-process load child's fixture is restored under a Unix home");
        }

        _fixture = new TempDirectory();
        TempDirectory fixture = _fixture;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _fixture?.Dispose();
        using CancellationTokenSource timeout = new(TierTimeout.CommandBound);
        string repository = Directory.CreateDirectory(fixture.Combine("repo")).FullName;
        string solution = WriteFixture(fixture);
        ToolPackages packages = new(Directory.CreateDirectory(fixture.Combine("run-packages")).FullName, Directory.CreateDirectory(fixture.Combine("host-packages")).FullName);

        // The restore the gate's sandboxed restore does before the load, here a plain `dotnet restore` under a test-owned
        // home with no package source.
        Dictionary<string, string> restoreEnvironment = new(StringComparer.Ordinal)
        {
            ["HOME"] = OfflineConsumer.WarmHome(Directory.CreateDirectory(fixture.Combine("home")).FullName, DotnetHost.Resolve()),
            ["XDG_CACHE_HOME"] = Directory.CreateDirectory(fixture.Combine("xdg")).FullName,
            ["TMPDIR"] = Directory.CreateDirectory(fixture.Combine("tmp")).FullName,
            ["NUGET_PACKAGES"] = packages.RunFolder,
        };
        CommandRun restore = await CommandRunner.RunAsync("dotnet", ["restore", solution], repository, restoreEnvironment, timeout.Token);

        string run = Directory.CreateDirectory(fixture.Combine("run")).FullName;
        LoadRequest request = new(
            LoadRequest.CurrentSchema,
            GlobalProperties: null,
            [new LoadRequestTarget(solution, Path.Combine(run, "load-result-0.json"), Convert.ToHexString(RandomNumberGenerator.GetBytes(16)))]);
        string requestPath = Path.Combine(run, "load-request.json");
        LoadRequestFile.Write(request, requestPath);
        LoadChildInvocation invocation = new([solution], repository, repository, GlobalProperties: null, BubblewrapPath: "/usr/bin/bwrap", packages, Workspace: null);

        // MSBuildLocator exports the SDK's MSBuild paths into the process environment, which every child process of the other
        // rows in this assembly would inherit: the variables the run added are taken out again, the registration stays.
        Dictionary<string, string?> before = EnvironmentNow();
        int exitCode;
        try
        {
            exitCode = await LoadChildCommand.RunAsync([LoadChildProtocol.Subcommand, LoadChildProtocol.RequestOption, requestPath], timeout.Token);
        }
        finally
        {
            RestoreEnvironment(before);
        }

        return new InProcessLoadChildRun(repository, solution, invocation, request, run, restore, exitCode);
    }

    // App references Core and uses Core.Engine; each project is on this SDK's own target framework, so the restore needs no
    // package source.
    [UnsupportedOSPlatform("windows")]
    private static string WriteFixture(TempDirectory fixture)
    {
        _ = fixture.WriteFile("repo/Core/Core.csproj", OfflineConsumer.Project(string.Empty));
        _ = fixture.WriteFile("repo/Core/Engine.cs", "namespace Core\n{\n    public class Engine\n    {\n    }\n}\n");
        _ = fixture.WriteFile("repo/App/App.csproj", OfflineConsumer.Project(CheckFixtures.ProjectReferences("../Core/Core.csproj")));
        _ = fixture.WriteFile("repo/App/Thing.cs", "namespace App\n{\n    public class Thing\n    {\n        public Core.Engine Part = new Core.Engine();\n    }\n}\n");
        return fixture.WriteFile("repo/Fixture.slnx", "<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"Core/Core.csproj\" />\n</Solution>\n");
    }

    private static void RestoreEnvironment(Dictionary<string, string?> before)
    {
        foreach ((string name, string? value) in EnvironmentNow())
        {
            if (!before.TryGetValue(name, out string? original) || !string.Equals(original, value, StringComparison.Ordinal))
            {
                Environment.SetEnvironmentVariable(name, before.GetValueOrDefault(name));
            }
        }
    }

    private static Dictionary<string, string?> EnvironmentNow()
    {
        Dictionary<string, string?> variables = [with(StringComparer.Ordinal)];
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            variables[(string)entry.Key] = entry.Value as string;
        }

        return variables;
    }
}
