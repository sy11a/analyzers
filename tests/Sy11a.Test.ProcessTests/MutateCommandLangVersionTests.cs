using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Arch.Tests;
using Sy11a.Lint.Tests;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// #1541: the production project's `langVersion` fact reaches the `language-version` key of the Stryker config through the two
// real flows of `mutate`: `mutate --full` (MutateFullCommand.RunAsync to MutateCommand.RunSelectedAsync to RunPairsAsync, whose
// `langVersionOf` lambda reads the fact) and `mutate --affected` (MutateCommand.RunAffectedAsync to RunFromContextAsync to the
// pair delegate of BuildAffectedPairDelegate, which reads it too). A fake `dotnet` stands for the restore and the graph read (it
// writes the facts files, as in MutateFullGraphTests), a fake Stryker answers with an empty mutation report (as in
// StrykerPairRunLangVersionTests), and the `stryker-config.json` the run left in the temp root is read back. The pinned Stryker
// install is found in a cache of the row's own (XDG_CACHE_HOME, so the class joins the environment collection): the verified
// nupkg is copied from the machine's real cache (the installer accepts an existing install whose nupkg hash matches) and the
// tool next to it is the fake. The medium tier keeps the sandbox of the Stryker run out of the row; the docker preflight is
// answered through its seam, which is put back. The rows skip on a host without the restore sandbox (RestoreSandboxHost).
[Collection(EnvironmentCollection.Name)]
[SupportedOSPlatform("linux")]
public sealed class MutateCommandLangVersionTests : IDisposable
{
    private const string StrykerVersion = "5.0.0";

    private readonly TempDirectory _temp = new();

    private readonly string? _xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");

    private readonly string _realCache;

    public MutateCommandLangVersionTests()
    {
        _realCache = _xdg is { Length: > 0 } && Path.IsPathRooted(_xdg)
            ? _xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", _xdg);
        PreflightChecks.DockerProblemSeam = null;
        _temp.Dispose();
    }

    private string TempRoot => _temp.Combine("tool-temp");

    private string TestProjectPath => _temp.Combine("src", "Lib.Tests", "Lib.Tests.csproj");

    private string ProductionProjectPath => _temp.Combine("src", "Lib", "Lib.csproj");

    private string Target => _temp.Combine("Lib.slnx");

    // The fake `dotnet`: restore succeeds; the msbuild call writes the files the targets file would (a reference list and a facts
    // file per project, the production project's carrying `langVersion`).
    private string FakeDotnet(string langVersion)
    {
        return InProcessRun.WriteExecutable(_temp.Combine("fakebin", "dotnet"), $$"""
            #!/bin/sh
            if [ "$1" = "restore" ]; then exit 0; fi
            for arg in "$@"; do
              case "$arg" in
                -p:{{TestGraphProtocol.RunDirProperty}}=*) dir="${arg#-p:{{TestGraphProtocol.RunDirProperty}}=}" ;;
              esac
            done
            printf '%s\n' "{{TestProjectPath}}" "{{ProductionProjectPath}}" > "$dir/test.ref.txt"
            printf '%s\n' "{{ProductionProjectPath}}" > "$dir/prod.ref.txt"
            printf '%s\n' "project={{TestProjectPath}}" "isTestProject=true" "isTestingPlatformApplication=" "tier=medium" "targetPath=/x/Lib.Tests.dll" "targetFrameworks=" > "$dir/test.test.txt"
            printf '%s\n' "project={{ProductionProjectPath}}" "isTestProject=" "isTestingPlatformApplication=" "tier=" "targetPath=/x/Lib.dll" "targetFrameworks=" "langVersion={{langVersion}}" > "$dir/prod.test.txt"
            """);
    }

    // The pinned Stryker in a cache of the row's own: the real, hash-verified nupkg and a fake tool next to it.
    private void InstallFakeStryker()
    {
        const string nupkgName = "dotnet-stryker." + StrykerVersion + ".nupkg";
        string nupkg = Path.Combine(_realCache, "sy11a-test", "stryker", StrykerVersion, nupkgName);
        Assert.True(File.Exists(nupkg), $"the verified dotnet-stryker nupkg is missing at '{nupkg}': run `sy11a-test mutate --affected` once to download it.");

        string cacheRoot = _temp.Combine("xdg-cache");
        string versionDirectory = Path.Combine(cacheRoot, "sy11a-test", "stryker", StrykerVersion);
        _ = Directory.CreateDirectory(versionDirectory);
        File.Copy(nupkg, Path.Combine(versionDirectory, nupkgName));
        _ = InProcessRun.WriteExecutable(
            Path.Combine(versionDirectory, "tool", "dotnet-stryker"),
            "#!/bin/sh\nmkdir -p \"$4/reports\"\necho '{\"files\":{}}' > \"$4/reports/mutation-report.json\"\n");
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", cacheRoot);
        PreflightChecks.DockerProblemSeam = static (_, _) => Task.FromResult<string?>(null);
    }

    // A repository (the temp directory) of one production project with one source file, one medium test project and the
    // solution, committed as the base; `changeSource` then edits the source and commits it again, so `--affected` against
    // `HEAD~1` has one changed `.cs` file under the production project.
    private async Task<string> InitRepositoryAsync(string langVersion, bool changeSource)
    {
        _ = _temp.WriteFile("Lib.slnx", "<Solution />");
        _ = _temp.WriteFile("src/Lib/Lib.csproj", "<Project />");
        _ = _temp.WriteFile("src/Lib/A.cs", "namespace Lib;\n\npublic static class A\n{\n    public static int Add(int a, int b)\n    {\n        return a + b;\n    }\n}\n");
        _ = _temp.WriteFile("src/Lib.Tests/Lib.Tests.csproj", "<Project />");
        _ = FakeDotnet(langVersion);
        await Git.InitAsync(_temp.Path);
        await InProcessRun.CommitAllAsync(_temp.Path, "initial");
        if (changeSource)
        {
            _ = _temp.WriteFile("src/Lib/A.cs", "namespace Lib;\n\npublic static class A\n{\n    public static int Add(int a, int b)\n    {\n        return a - b;\n    }\n}\n");
            await InProcessRun.CommitAllAsync(_temp.Path, "change");
        }

        return FakeDotnetPath;
    }

    private string FakeDotnetPath => _temp.Combine("fakebin", "dotnet");

    // `run` under a sandbox decision of the row's own repository, with stderr captured; the row skips on a host without the
    // restore sandbox.
    private async Task<(int ExitCode, string Stderr)> InSandboxAsync(Func<TestSandboxDecision, Task<int>> run)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_temp.Path);
        InstallFakeStryker();
        using TestSandboxDecision sandbox = new(_temp.Path);
        return await StderrCapture.RunAsync(async () => await run(sandbox));
    }

    // The `stryker-config` object of every config the run wrote, by the project file name it names.
    private Dictionary<string, JsonElement> ConfigsByProject()
    {
        Dictionary<string, JsonElement> configs = [with(StringComparer.Ordinal)];
        foreach (string file in Directory.EnumerateFiles(Path.Combine(TempRoot, "stryker"), "stryker-config.json", SearchOption.AllDirectories))
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
            JsonElement config = document.RootElement.GetProperty("stryker-config").Clone();
            configs.Add(config.GetProperty("project").GetString()!, config);
        }

        return configs;
    }

    [Theory]
    [InlineData("latest", "preview")]
    [InlineData("12.0", "CSharp12")]
    public async Task MutateFull_WritesTheProductionLangVersionIntoTheConfigOfThePairAsync(string langVersion, string expected)
    {
        string dotnetPath = await InitRepositoryAsync(langVersion, changeSource: false);

        (int exitCode, string stderr) = await InSandboxAsync(async sandbox => await MutateFullCommand.RunAsync(
            Target, TempRoot, _temp.Combine("out", "full.json"), _temp.Path, _temp.Path, sandbox, dotnetPath,
            shard: null, timeBudget: null, TestContext.Current.CancellationToken));

        Assert.True(exitCode is 0, stderr);
        JsonElement config = Assert.Single(ConfigsByProject()).Value;
        Assert.Equal("Lib.csproj", config.GetProperty("project").GetString());
        Assert.Equal(expected, config.GetProperty("language-version").GetString());
    }

    [Theory]
    [InlineData("latest", "preview")]
    [InlineData("12.0", "CSharp12")]
    public async Task MutateAffected_WritesTheProductionLangVersionIntoTheConfigOfThePairAsync(string langVersion, string expected)
    {
        string dotnetPath = await InitRepositoryAsync(langVersion, changeSource: true);

        (int exitCode, string stderr) = await InSandboxAsync(async sandbox => await MutateCommand.RunAffectedAsync(
            Target, TempRoot, _temp.Combine("out", "affected.json"), _temp.Path, baseRefOverride: "HEAD~1", _temp.Path, sandbox, dotnetPath,
            TestContext.Current.CancellationToken));

        Assert.True(exitCode is 0, stderr);
        JsonElement config = Assert.Single(ConfigsByProject()).Value;
        Assert.Equal("Lib.csproj", config.GetProperty("project").GetString());
        Assert.Contains("A.cs", Assert.Single(config.GetProperty("mutate").EnumerateArray()).GetString(), StringComparison.Ordinal);
        Assert.Equal(expected, config.GetProperty("language-version").GetString());
    }
}
