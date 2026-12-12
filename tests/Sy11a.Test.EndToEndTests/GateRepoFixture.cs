using System.Globalization;
using System.Text.RegularExpressions;
using Sy11a.Lint.Tests;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// One temporary git repository (Lib, and a small, a medium and a large test project over it) that consumes the packed
/// Sy11a.Analyzers the way a consumer does. Shared by the scenarios; each scenario resets it to the initial commit,
/// optionally commits its own baseline (what origin/master points at), then commits its change.
/// </summary>
public sealed class GateRepoFixture : IAsyncLifetime
{
    internal const string SmallTest = "src/Lib.SmallTests/NetworkTests.cs";
    internal const string FlakyTest = "src/Lib.MediumTests/FlakyTests.cs";
    internal const string LibSource = "src/Lib/Calculator.cs";

    private readonly PackedPolicy _policy;
    private readonly string _wrapper;
    private int _runs;

    public GateRepoFixture(PackedPolicy policy)
    {
        _policy = policy;
        // The repository sits one level below a wrapper that holds the NuGet.config (see PackedPolicy.WriteNuGetConfig).
        _wrapper = Path.Combine(Path.GetTempPath(), "sy11a-test-e2e-" + Guid.NewGuid().ToString("N"));
        Root = Path.Combine(_wrapper, "repo");
        OutputDirectory = Path.Combine(_wrapper, "out");
        MarkerDirectory = Path.Combine(_wrapper, "markers");
        FakeBinDirectory = Path.Combine(_wrapper, "fakebin");
        TempDirectory = Path.Combine(_wrapper, "tmp");
        _ = Directory.CreateDirectory(OutputDirectory);
        _ = Directory.CreateDirectory(MarkerDirectory);
        _ = Directory.CreateDirectory(FakeBinDirectory);
        _ = Directory.CreateDirectory(TempDirectory);

        ToolHarness.CopyDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", "Gate"), Root);
        policy.WriteNuGetConfig(Root);
        WriteBuildProps();
        WriteArchitectureManifest();
        File.WriteAllText(Path.Combine(Root, ".gitignore"), "bin/\nobj/\n");
        File.Copy(Path.Combine(ToolHarness.FindRepositoryRoot(), "global.json"), Path.Combine(Root, "global.json"));
    }

    public string Root { get; }

    public string OutputDirectory { get; }

    /// <summary>
    /// Where the flaky test's marker files live; a scenario takes a fresh one from <see cref="NewMarkerPath"/>.
    /// </summary>
    public string MarkerDirectory { get; }

    /// <summary>
    /// An empty directory a scenario puts a fake executable into and puts first on PATH.
    /// </summary>
    public string FakeBinDirectory { get; }

    /// <summary>
    /// A temp directory below the wrapper, outside the repository: a run that gets it as TMPDIR makes its trees (the
    /// vacuity base tree) where the wrapper's NuGet.config is found.
    /// </summary>
    public string TempDirectory { get; }

    public string InitialSha { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        await Git.InitAsync(Root);
        _ = await Git.RunAsync(Root, "add", "-A");
        _ = await Git.RunAsync(Root, "commit", "-q", "-m", "initial");
        await Git.SetOriginHeadAsync(Root);
        InitialSha = await Git.RunAsync(Root, "rev-parse", "HEAD");
        await ToolHarness.RestoreAsync(Root, RunEnvironment());
    }

    /// <summary>
    /// Back to the initial commit (a fixed SHA): origin/master and master point at it, the working tree is clean, no
    /// earlier run's results are left and origin/HEAD is set. bin/ and obj/ stay (ignored), so the build is incremental.
    /// </summary>
    public async Task ResetAsync()
    {
        _ = await Git.RunAsync(Root, "update-ref", "refs/remotes/origin/master", InitialSha);
        _ = await Git.RunAsync(Root, "checkout", "-q", "-f", "-B", "master", InitialSha);
        _ = await Git.RunAsync(Root, "clean", "-fdq");
        _ = await Git.RunAsync(Root, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/master");
        foreach (string file in Directory.GetFiles(FakeBinDirectory))
        {
            File.Delete(file);
        }
    }

    public string NewMarkerPath() => Path.Combine(MarkerDirectory, Guid.NewGuid().ToString("N") + ".marker");

    public string FullPath(string relativePath) => Path.Combine(Root, relativePath);

    /// <summary>
    /// Replaces the first <paramref name="oldText"/> in the file; a text that is not there is a broken test, not a no-op.
    /// </summary>
    public void Replace(string relativePath, string oldText, string newText)
    {
        string path = FullPath(relativePath);
        string content = File.ReadAllText(path);
        Assert.Contains(oldText, content, StringComparison.Ordinal);
        File.WriteAllText(path, content.Replace(oldText, newText, StringComparison.Ordinal));
    }

    public void Write(string relativePath, string content) => File.WriteAllText(FullPath(relativePath), content);

    public void Append(string relativePath) => File.AppendAllText(FullPath(relativePath), "// edit" + Environment.NewLine);

    /// <summary>
    /// Commits the working tree and makes it what origin/master points at: the scenario's own baseline.
    /// </summary>
    public async Task CommitBaselineAsync()
    {
        _ = await Git.RunAsync(Root, "add", "-A");
        _ = await Git.RunAsync(Root, "commit", "-q", "-m", "scenario baseline");
        _ = await Git.RunAsync(Root, "update-ref", "refs/remotes/origin/master", "refs/heads/master");
    }

    /// <summary>
    /// Commits the working tree as the change under test (origin/master stays at the baseline).
    /// </summary>
    public async Task CommitChangeAsync()
    {
        _ = await Git.RunAsync(Root, "add", "-A");
        _ = await Git.RunAsync(Root, "commit", "-q", "-m", "change");
    }

    /// <summary>
    /// The policy's environment plus an http cache private to this fixture: NuGet Audit reads the vulnerability data
    /// through the http cache on every restore, and a cache shared with other test runs fails with "being used by
    /// another process" under load (#399). The fixture's own runs reuse it. The policy's own entries come first, so a
    /// scenario's environment still replaces them.
    /// </summary>
    private Dictionary<string, string> RunEnvironment()
    {
        return new(_policy.Environment, StringComparer.Ordinal)
        {
            ["NUGET_HTTP_CACHE_PATH"] = Path.Combine(_wrapper, "http-cache"),
        };
    }

    /// <summary>
    /// `sy11a-test check <paramref name="arguments"/>` on the repository, SARIF written outside it, for
    /// <see cref="GateToolHarness.RunAsync"/>. Environment entries replace the inherited ones; PATH, when given, is put in
    /// front of the inherited PATH.
    /// </summary>
    internal GateRun Check(IReadOnlyDictionary<string, string>? environment, params string[] arguments)
        => CheckTarget(Root, environment, arguments);

    /// <summary>
    /// Like <see cref="Check"/>, with <paramref name="target"/> (a path under the repository) as the check target.
    /// </summary>
    internal GateRun CheckTarget(string target, IReadOnlyDictionary<string, string>? environment, params string[] arguments)
    {
        string sarifPath = Path.Combine(OutputDirectory, string.Create(CultureInfo.InvariantCulture, $"check-{++_runs}.sarif"));
        Dictionary<string, string> variables = RunEnvironment();
        if (environment is not null)
        {
            foreach (KeyValuePair<string, string> entry in environment)
            {
                variables[entry.Key] = entry.Value;
            }
        }

        return new GateRun(Root, ["check", .. arguments, target, "--output", sarifPath], variables, sarifPath);
    }

    /// <summary>
    /// `sy11a-test mutate <paramref name="arguments"/>` on the repository, the JSON report written outside it, for
    /// <see cref="GateToolHarness.RunAsync"/>. Environment entries replace the inherited ones.
    /// </summary>
    internal GateRun Mutate(IReadOnlyDictionary<string, string> environment, params string[] arguments)
    {
        string reportPath = Path.Combine(OutputDirectory, string.Create(CultureInfo.InvariantCulture, $"mutate-{++_runs}.json"));
        Dictionary<string, string> variables = RunEnvironment();
        foreach (KeyValuePair<string, string> entry in environment)
        {
            variables[entry.Key] = entry.Value;
        }

        return new GateRun(Root, ["mutate", .. arguments, Root, "--output", reportPath], variables, reportPath);
    }

    /// <summary>
    /// Like <see cref="Mutate"/>, without `--output`: the JSON goes where the tool puts it by default, under the
    /// repository. The run's <see cref="CheckRun.SarifPath"/> is that default path.
    /// </summary>
    internal GateRun MutateToDefaultOutput(IReadOnlyDictionary<string, string> environment, params string[] arguments)
    {
        Dictionary<string, string> variables = RunEnvironment();
        foreach (KeyValuePair<string, string> entry in environment)
        {
            variables[entry.Key] = entry.Value;
        }

        return new GateRun(Root, ["mutate", .. arguments, Root], variables, DefaultMutateJson);
    }

    /// <summary>
    /// Where `mutate` writes its JSON when `--output` is not given.
    /// </summary>
    public string DefaultMutateJson => Path.Combine(Root, "artifacts", "sy11a-test", "mutate.json");

    /// <summary>
    /// Takes a test project out of the solution and deletes its directory (a scenario that must not need Docker removes
    /// the medium and the large one).
    /// </summary>
    public void RemoveProject(string projectName)
    {
        Replace("Gate.slnx", $"  <Project Path=\"src/{projectName}/{projectName}.csproj\" />\n", string.Empty);
        Directory.Delete(FullPath("src/" + projectName), recursive: true);
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_wrapper, recursive: true);
        }
        catch (IOException)
        {
        }

        return ValueTask.CompletedTask;
    }

    // The repository consumes the packed package through central package management (xunit.v3 and coverlet.MTP at the
    // versions this repository pins, so the shape rules stay quiet; a package version set inline is itself a finding).
    private void WriteBuildProps()
    {
        string pinned = File.ReadAllText(Path.Combine(ToolHarness.FindRepositoryRoot(), "Directory.Packages.props"));
        File.WriteAllText(
            Path.Combine(Root, "Directory.Packages.props"),
            $"""
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
              </PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="Sy11a.Analyzers" Version="[{_policy.PackageVersion}]" />
                <PackageVersion Include="xunit.v3" Version="{PinnedVersion(pinned, "xunit.v3")}" />
                <PackageVersion Include="coverlet.MTP" Version="{PinnedVersion(pinned, "coverlet.MTP")}" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(
            Path.Combine(Root, "Directory.Build.props"),
            """
            <Project>
              <ItemGroup>
                <PackageReference Include="Sy11a.Analyzers" PrivateAssets="all" />
              </ItemGroup>
            </Project>
            """);
    }

    // Every consumer of the package needs an architecture.yaml above its projects (0003 R-036). The repository root gets
    // the allow-everything manifest, committed with the initial commit, so the fresh clones have it too.
    private void WriteArchitectureManifest() =>
        File.WriteAllText(Path.Combine(Root, "architecture.yaml"), ArchitectureManifests.AllowEverything);

    private static string PinnedVersion(string packageProps, string package)
    {
        Match match = Regex.Match(
            packageProps,
            "<PackageVersion\\s+Include=\"" + Regex.Escape(package) + "\"\\s+Version=\"([^\"]+)\"",
            RegexOptions.None,
            TimeSpan.FromSeconds(5));
        Assert.True(match.Success, $"{package} is not pinned in Directory.Packages.props");
        return match.Groups[1].Value;
    }
}
