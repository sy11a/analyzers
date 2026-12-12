using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Sy11a.Lint.Tests;

/// <summary>
/// tools/release/check-policy-closure.sh against tiny hand-made nupkgs: the analyzers closure comparison and the
/// single YamlDotNet.dll (the package's lib/net10.0 build, under tools/net11.0/any/) the Sy11a.Lint package must ship, pinned by lint-yamldotnet.sha256.
/// </summary>
public sealed class PolicyClosureScriptTests : IDisposable
{
    private const string YamlEntry = "tools/net11.0/any/YamlDotNet.dll";
    private const string DllName = "analyzers/dotnet/cs/Sy11a.Analyzers.dll";
    private const string PropsName = "buildTransitive/Sy11a.Analyzers.props";
    private const string BuildName = "build/Sy11a.Analyzers.props";

    private static readonly byte[] _dllBytes = Encoding.UTF8.GetBytes("analyzer dll");
    private static readonly byte[] _propsBytes = Encoding.UTF8.GetBytes("<Project />");
    private static readonly byte[] _buildBytes = Encoding.UTF8.GetBytes("<Project><!-- build --></Project>");
    private static readonly byte[] _yamlBytes = Encoding.UTF8.GetBytes("yaml net10.0 bytes");
    private static readonly byte[] _tasksBytes = [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00];
    private const string TasksName = "buildTransitive/Sy11a.Analyzers.Tasks.dll";
    private const string MetricsName = "buildTransitive/Sy11a.Metrics.dll";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-closure-script-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void WriteNupkg(string path, params (string Name, byte[] Content)[] entries)
    {
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach ((string name, byte[] content) in entries)
        {
            using Stream stream = archive.CreateEntry(name).Open();
            stream.Write(content);
        }
    }

    private string Prepare(
        (string Name, byte[] Content)[] lintEntries,
        string? shaFile,
        string packedDllContentOverride = "",
        string analyzersClosureHash = "",
        bool packBuild = false,
        string extraClosureLines = "",
        string packedBuildContentOverride = "",
        (string Name, byte[] Content)[]? extraPacked = null)
    {
        byte[] packedDll = packedDllContentOverride.Length > 0 ? Encoding.UTF8.GetBytes(packedDllContentOverride) : _dllBytes;
        byte[] packedBuild = packedBuildContentOverride.Length > 0 ? Encoding.UTF8.GetBytes(packedBuildContentOverride) : _buildBytes;
        (string Name, byte[] Content)[] analyzerEntries = packBuild
            ? [(DllName, packedDll), (PropsName, _propsBytes), (BuildName, packedBuild)]
            : [(DllName, packedDll), (PropsName, _propsBytes)];
        analyzerEntries = [.. analyzerEntries, .. extraPacked ?? []];
        WriteNupkg(Path.Combine(_root, "Sy11a.Analyzers.1.0.0.nupkg"), analyzerEntries);
        WriteNupkg(Path.Combine(_root, "Sy11a.Lint.1.0.0.nupkg"), lintEntries);

        string dllHash = analyzersClosureHash.Length > 0 ? analyzersClosureHash : Hash(_dllBytes);
        string closure = Path.Combine(_root, "policy-closure.txt");
        File.WriteAllText(
            closure,
            $"package sy11a.analyzers 1.0.0\ndll sy11a.analyzers {DllName} {dllHash}\nfile sy11a.analyzers {PropsName} {Hash(_propsBytes)}\n{extraClosureLines}");
        if (shaFile is not null)
        {
            File.WriteAllText(Path.Combine(_root, "lint-yamldotnet.sha256"), shaFile);
        }

        return closure;
    }

    private async Task<(int ExitCode, string Output, string Errors)> RunAsync(string closure)
    {
        ProcessStartInfo startInfo = new("sh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(Path.Combine(ToolHarness.FindRepositoryRoot(), "tools", "release", "check-policy-closure.sh"));
        startInfo.ArgumentList.Add(_root);
        startInfo.ArgumentList.Add(closure);

        using Process process = Process.Start(startInfo)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await stdout, await stderr);
    }

    private static (string Name, byte[] Content)[] Lint(params (string Name, byte[] Content)[] extra)
        => [("tools/net11.0/any/Sy11a.Lint.dll", Encoding.UTF8.GetBytes("lint")), .. extra];

    [Fact]
    public async Task Passes_WhenTheNet10YamlDotNetMatchesThePinnedHashAsync()
    {
        string closure = Prepare(Lint((YamlEntry, _yamlBytes)), Hash(_yamlBytes) + "\n");

        (int exitCode, string output, string errors) = await RunAsync(closure);

        Assert.True(exitCode is 0, errors);
        Assert.Contains("2 files match", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fails_WhenTheYamlDotNetHashDiffersFromThePinAsync()
    {
        string pinned = Hash(Encoding.UTF8.GetBytes("other bytes"));
        string closure = Prepare(Lint((YamlEntry, _yamlBytes)), pinned);

        (int exitCode, _, string errors) = await RunAsync(closure);

        Assert.Equal(1, exitCode);
        Assert.Contains($"{YamlEntry} SHA-256 mismatch: package={Hash(_yamlBytes)} lint-yamldotnet.sha256={pinned}", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tools/net8.0/any/YamlDotNet.dll")]
    [InlineData("tools/netstandard2.0/any/YamlDotNet.dll")]
    public async Task Fails_WhenYamlDotNetSitsAtAnotherPathAsync(string path)
    {
        string closure = Prepare(Lint((path, _yamlBytes)), Hash(_yamlBytes));

        (int exitCode, _, string errors) = await RunAsync(closure);

        Assert.Equal(1, exitCode);
        Assert.Contains($"found 1: {path}", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fails_WhenTheCorrectYamlDotNetComesWithASecondCopyAsync()
    {
        string closure = Prepare(
            Lint((YamlEntry, _yamlBytes), ("tools/net8.0/any/YamlDotNet.dll", _yamlBytes)),
            Hash(_yamlBytes));

        (int exitCode, _, string errors) = await RunAsync(closure);

        Assert.Equal(1, exitCode);
        Assert.Contains("only one YamlDotNet.dll is allowed under tools/", errors, StringComparison.Ordinal);
        Assert.Contains("found 2:", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tools/YamlDotNet.dll")]
    [InlineData("tools/net11.0/any/yamldotnet.dll")]
    public async Task Fails_WhenTheCorrectYamlDotNetComesWithAnExtraEntryAsync(string extra)
    {
        string closure = Prepare(Lint((YamlEntry, _yamlBytes), (extra, _yamlBytes)), Hash(_yamlBytes));

        (int exitCode, _, string errors) = await RunAsync(closure);

        Assert.Equal(1, exitCode);
        Assert.Contains("only one YamlDotNet.dll is allowed under tools/", errors, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(extra, errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fails_WhenThereIsNoYamlDotNetEntryAsync()
    {
        string closure = Prepare(Lint(), Hash(_yamlBytes));

        (int exitCode, _, string errors) = await RunAsync(closure);

        Assert.Equal(1, exitCode);
        Assert.Contains("found none", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Fails_WhenThePinFileIsMissingOrBlankAsync(string? pin)
    {
        string closure = Prepare(Lint((YamlEntry, _yamlBytes)), pin);

        (int exitCode, _, string errors) = await RunAsync(closure);

        Assert.Equal(1, exitCode);
        Assert.Contains($"expected a non-empty lint-yamldotnet.sha256 file at '{Path.Combine(_root, "lint-yamldotnet.sha256")}'", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fails_WhenThePinFileHoldsOnlyWhitespaceAsync()
    {
        string closure = Prepare(Lint((YamlEntry, _yamlBytes)), " \n");

        (int exitCode, _, string errors) = await RunAsync(closure);

        Assert.Equal(1, exitCode);
        Assert.Contains($"expected a non-empty lint-yamldotnet.sha256 file at '{Path.Combine(_root, "lint-yamldotnet.sha256")}'", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fails_WhenTheLintPackageShipsAnAnalyzersPolicyDllAsync()
    {
        string closure = Prepare(
            Lint((YamlEntry, _yamlBytes), ("tools/net11.0/any/Sy11a.Analyzers.Policy.dll", _dllBytes)),
            Hash(_yamlBytes));

        (int exitCode, string output, string errors) = await RunAsync(closure);

        Assert.Equal(1, exitCode);
        Assert.Contains("tools/net11.0/any/Sy11a.Analyzers.Policy.dll", output, StringComparison.Ordinal);
        Assert.Contains("analyzers DLLs under tools/", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fails_WhenThePackedAnalyzersDifferFromTheClosureAsync()
    {
        string closure = Prepare(Lint((YamlEntry, _yamlBytes)), Hash(_yamlBytes), packedDllContentOverride: "tampered");

        (int exitCode, _, string errors) = await RunAsync(closure);

        Assert.Equal(1, exitCode);
        Assert.Contains("the packed Sy11a.Analyzers does not match the closure file", errors, StringComparison.Ordinal);
    }

    // #472 (decision 0009): the closure also hashes Sy11a.Analyzers' own build/ folder under the msbuild tag, and the script
    // compares it with the packed one just like analyzers/ and buildTransitive/.
    [Fact]
    public async Task Passes_WhenThePackedBuildFolderIsListedUnderTheMsbuildTagAsync()
    {
        string closure = Prepare(
            Lint((YamlEntry, _yamlBytes)),
            Hash(_yamlBytes),
            packBuild: true,
            extraClosureLines: $"msbuild sy11a.analyzers {BuildName} {Hash(_buildBytes)}\n");

        (int exitCode, string output, string errors) = await RunAsync(closure);

        Assert.True(exitCode is 0, errors);
        Assert.Contains("3 files match", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fails_WhenAPackedBuildFileIsNotListedInTheClosureAsync()
    {
        string closure = Prepare(Lint((YamlEntry, _yamlBytes)), Hash(_yamlBytes), packBuild: true);

        (int exitCode, string output, string errors) = await RunAsync(closure);

        Assert.Equal(1, exitCode);
        Assert.Contains(BuildName, output, StringComparison.Ordinal);
        Assert.Contains("the packed Sy11a.Analyzers does not match the closure file", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fails_WhenAPackedBuildFileDiffersFromTheClosureAsync()
    {
        string closure = Prepare(
            Lint((YamlEntry, _yamlBytes)),
            Hash(_yamlBytes),
            packBuild: true,
            extraClosureLines: $"msbuild sy11a.analyzers {BuildName} {Hash(_buildBytes)}\n",
            packedBuildContentOverride: "<Project><Evil /></Project>");

        (int exitCode, string output, string errors) = await RunAsync(closure);

        Assert.Equal(1, exitCode);
        Assert.Contains(BuildName, output, StringComparison.Ordinal);
        Assert.Contains("the packed Sy11a.Analyzers does not match the closure file", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fails_WhenTheClosureListsABuildFileThatIsNotPackedAsync()
    {
        string closure = Prepare(
            Lint((YamlEntry, _yamlBytes)),
            Hash(_yamlBytes),
            extraClosureLines: $"msbuild sy11a.analyzers {BuildName} {Hash(_buildBytes)}\n");

        (int exitCode, string output, string errors) = await RunAsync(closure);

        Assert.Equal(1, exitCode);
        Assert.Contains(BuildName, output, StringComparison.Ordinal);
        Assert.Contains("the packed Sy11a.Analyzers does not match the closure file", errors, StringComparison.Ordinal);
    }

    // The nupkg is Sy11a.Analyzers only; the third-party and trusted msbuild lines live in their own feeds and are ignored.
    [Fact]
    public async Task Passes_WhenTheClosureAlsoHoldsMsbuildLinesOfOtherPackagesAsync()
    {
        string closure = Prepare(
            Lint((YamlEntry, _yamlBytes)),
            Hash(_yamlBytes),
            extraClosureLines: $"msbuild meziantou.analyzer build/Meziantou.Analyzer.props {Hash(_buildBytes)}\nmsbuild xunit.analyzers/2.0.0 buildTransitive/x.props {Hash(_buildBytes)}\n");

        (int exitCode, string output, string errors) = await RunAsync(closure);

        Assert.True(exitCode is 0, errors);
        Assert.Contains("2 files match", output, StringComparison.Ordinal);
    }

    // #1368 C1: the precompiled task, and the Sy11a.Metrics.dll it depends on next to it, ship in buildTransitive and are
    // "file" lines of the closure like the other files there: the release check passes only when the packed dll is listed
    // with its own bytes.
    [Theory]
    [InlineData(TasksName, false, true)]
    [InlineData(TasksName, true, true)]
    [InlineData(TasksName, false, false)]
    [InlineData(MetricsName, false, true)]
    [InlineData(MetricsName, true, true)]
    [InlineData(MetricsName, false, false)]
    public async Task TheTaskDllAndItsMetricsDll_PassOnlyWhenListedWithTheirPackedBytesAsync(string name, bool tampered, bool listed)
    {
        byte[] packed = tampered ? [.. _tasksBytes, 0xFF] : _tasksBytes;
        string closure = Prepare(
            Lint((YamlEntry, _yamlBytes)),
            Hash(_yamlBytes),
            extraClosureLines: listed ? $"file sy11a.analyzers {name} {Hash(_tasksBytes)}\n" : string.Empty,
            extraPacked: [(name, packed)]);

        (int exitCode, string output, string errors) = await RunAsync(closure);

        bool passes = listed && !tampered;
        Assert.True(exitCode == (passes ? 0 : 1), output + errors);
        if (passes)
        {
            Assert.Contains("3 files match", output, StringComparison.Ordinal);
            return;
        }

        Assert.Contains(name, output, StringComparison.Ordinal);
        Assert.Contains("does not match the closure file", errors, StringComparison.Ordinal);
    }
}
