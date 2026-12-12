using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// #1369 S4-1b, the review's MAJOR 2 and its follow-up minor: Sy11a.Lint's real hash target (_Sy11aLintComputeContentHashes,
/// BeforeTargets="CoreCompile") resolves each policy and trusted package over $(NuGetPackageFolders) in order, the first
/// folder holding <c>&lt;id&gt;/&lt;version&gt;/.nupkg.metadata</c> (NuGet's marker), because sy11a-test builds with
/// --no-restore after a restore into a per-run packages folder, where a warm package stays in the fallback folder and not
/// under $(NuGetPackageRoot). The row builds a copy of this checkout's tree (RepositoryTreeCopy, so the live obj/ and bin/
/// are never written), first normally, then with global properties that override the copy's nuget.g.props, and reads the
/// closure the target writes (obj/Debug/policy-closure.txt). Every override build keeps NuGetPackageRoot at the host packages
/// root: the global properties reach the sibling projects the target builds, and the SDK finds a netstandard2.0 project's
/// reference assemblies (NETStandard.Library) under NuGetPackageRoot, so an empty root breaks Sy11a.Metrics' compile (CS0012,
/// CS0518). The hash target reads NuGetPackageRoot only when NuGetPackageFolders is empty, so the folder list alone decides:
/// - an empty first folder before the host packages root gives a closure byte-equal to the host root alone;
/// - a stub copy of one policy package (with its marker and one changed analyzer file) in that first folder is the one
///   hashed, and only that package's lines change: the first folder wins;
/// - with no folder holding the packages the build fails with SY-MANIFEST.
/// The row skips when the copy cannot be restored (the host packages root lacks the packages and no feed serves them).
/// Vacuity: on 53b149a64^ the target globbed $(NuGetPackageRoot) alone (the host root here), so the stub in the first folder
/// was never read (no line changes) and a folder list with no packages still built.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class LintPackageFoldersTests : IDisposable
{
    private const string StubbedPackage = "microsoft.codeanalysis.bannedapianalyzers";

    private readonly CacheDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string RepositoryRoot { get; } = Sy11a.Lint.Tests.RepositoryRoot.Find();

    [Fact]
    public async Task TheHashTarget_TakesEachPackageFromTheFirstFolderThatHoldsIt_AndFailsWithSyManifestWhenNoneDoesAsync()
    {
        string tree = await RepositoryTreeCopy.CreateAsync(RepositoryRoot, _temp.Combine("tree"));
        string lint = Path.Combine(tree, "src", "Sy11a.Lint", "Sy11a.Lint.csproj");
        (int restoreExit, string restoreOutput) = await DotnetAsync(tree, "restore", lint);
        Assert.SkipWhen(restoreExit is not 0, "the copy cannot be restored (the host packages root lacks the packages): " + restoreOutput);
        (int buildExit, string buildOutput) = await DotnetAsync(tree, "build", lint, "--no-restore");
        Assert.True(buildExit is 0, buildOutput);
        string hostRoot = await HostRootOfAsync(lint);
        string empty = Folder("empty-packages");

        string single = await ClosureAsync(lint, hostRoot, hostRoot);
        string twoFolders = await ClosureAsync(lint, hostRoot, empty + ";" + hostRoot);
        StubPackage(hostRoot, empty, VersionOf(single, StubbedPackage));
        string stubbed = await ClosureAsync(lint, hostRoot, empty + ";" + hostRoot);
        string none = Folder("no-packages");
        (int missingExit, string missingOutput) = await DotnetAsync(tree, WithFolders(lint, hostRoot, none));

        Assert.Equal(single, twoFolders, StringComparer.Ordinal);
        List<string> changed = [.. Lines(stubbed).Except(Lines(single), StringComparer.Ordinal)];
        Assert.NotEmpty(changed);
        Assert.All(changed, line => Assert.Contains($" {StubbedPackage} ", line, StringComparison.Ordinal));
        Assert.Contains(changed, line => line.StartsWith($"dll {StubbedPackage} analyzers/", StringComparison.Ordinal));
        Assert.NotEqual(0, missingExit);
        Assert.Contains("SY-MANIFEST", missingOutput, StringComparison.Ordinal);
    }

    private string Folder(string name) => Directory.CreateDirectory(_temp.Combine(name)).FullName + "/";

    private static string[] Lines(string closure) => closure.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    // The version of `id` in the closure's `package <id> <version>` line.
    private static string VersionOf(string closure, string id)
    {
        string line = Assert.Single(Lines(closure), l => l.StartsWith($"package {id} ", StringComparison.Ordinal));
        return line[$"package {id} ".Length..].Trim();
    }

    // The copy's build of Sy11a.Lint with NuGetPackageRoot and NuGetPackageFolders given as global properties, which win over
    // the copy's nuget.g.props; asserted to pass: the closure the hash target wrote.
    private static async Task<string> ClosureAsync(string lint, string packageRoot, string packageFolders)
    {
        (int exitCode, string output) = await DotnetAsync(Path.GetDirectoryName(lint)!, WithFolders(lint, packageRoot, packageFolders));
        Assert.True(exitCode is 0, output);
        return await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(lint)!, "obj", "Debug", "policy-closure.txt"), Token);
    }

    // The arguments of that build: `--no-restore` and no project-reference builds (the first normal build made them); the
    // quotes keep the folder list, which holds ';', one property value.
    private static string[] WithFolders(string lint, string packageRoot, string packageFolders)
        => ["build", lint, "--no-restore", "-p:BuildProjectReferences=false", "-p:NuGetPackageRoot=" + packageRoot, "-p:NuGetPackageFolders=\"" + packageFolders + "\""];

    // `dotnet` with `arguments` on the host: the exit code and the output's tail.
    private static async Task<(int ExitCode, string Output)> DotnetAsync(string workingDirectory, params string[] arguments)
    {
        BuildProcessResult result = await BuildProcess.RunAsync(DotnetHost.Resolve(), [.. arguments, "-nologo", "-noAutoResponse", "-nodeReuse:false"], workingDirectory, environment: null, sandbox: null, Token);
        return (result.ExitCode, OutputTail.Tail(result.Output, 40));
    }

    // The host packages root the copy's restore used: the first packages folder of Sy11a.Lint's lock file, with a trailing
    // slash.
    private static async Task<string> HostRootOfAsync(string lint)
    {
        using JsonDocument assets = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(lint)!, "obj", "project.assets.json"), Token));
        return Path.TrimEndingDirectorySeparator(assets.RootElement.GetProperty("packageFolders").EnumerateObject().First().Name) + "/";
    }

    // A stub of the policy package `StubbedPackage` in `folder`: a copy of the host root's extraction with NuGet's marker
    // (`<id>/<version>/.nupkg.metadata`) and one analyzer file changed, so its hash line differs from the host's.
    private static void StubPackage(string hostRoot, string folder, string version)
    {
        string source = Path.Combine(hostRoot, StubbedPackage, version);
        string stub = Path.Combine(folder, StubbedPackage, version);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(stub, Path.GetRelativePath(source, file));
            _ = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        string marker = Path.Combine(stub, ".nupkg.metadata");
        if (!File.Exists(marker))
        {
            File.WriteAllText(marker, "{\"version\":2,\"contentHash\":\"stub\",\"source\":null}");
        }

        string analyzer = Directory.EnumerateFiles(Path.Combine(stub, "analyzers"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).First();
        File.AppendAllText(analyzer, "stub");
    }
}
