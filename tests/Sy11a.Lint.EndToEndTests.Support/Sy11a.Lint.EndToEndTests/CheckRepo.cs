using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// The per-test state and helpers of the e2e classes that run the real sy11a-lint against fixture solutions copied to an
/// isolated temp root (see <see cref="PolicyConsumerRepository"/>). Each such class owns one, so the classes run in parallel.
/// </summary>
public sealed class CheckRepo : IDisposable
{
    // Redefines CoreCompile as empty, so the project never reaches Csc and the build logger records no compiled project for
    // it; each build is counted in builds.txt.
    public const string NoCompileTargets = """
        <Project>
          <Target Name="CoreCompile" />
          <Target Name="CountBuild" BeforeTargets="CoreCompile">
            <WriteLinesToFile File="$(MSBuildProjectDirectory)/builds.txt" Lines="build" Overwrite="false" />
          </Target>
        </Project>
        """;

    private readonly PolicyConsumerRepository _repository;

    public CheckRepo(PackedPolicy policy)
        : this(policy, E2eRoot.Path)
    {
    }

    /// <summary>
    /// A repository whose temp root is created under <paramref name="baseDirectory"/> (for example /tmp, whatever TMPDIR says).
    /// </summary>
    public CheckRepo(PackedPolicy policy, string baseDirectory)
    {
        Policy = policy;
        _repository = new PolicyConsumerRepository(policy, "sy11a-lint-e2e-", baseDirectory);
    }

    public PackedPolicy Policy { get; }

    public string Wrapper => _repository.Wrapper;

    public string Root => _repository.Root;

    public void Dispose() => _repository.Dispose();

    public static JsonNode[] ResultsOf(ToolRun run, string ruleId) =>
        [.. Results(run.Sarif).Where(r => string.Equals((string?)r["ruleId"], ruleId, StringComparison.Ordinal))];

    public static string[] SyRuleIds(ToolRun run) =>
        [.. Results(run.Sarif).Select(r => (string?)r["ruleId"]).OfType<string>().Where(id => id.StartsWith("SY-", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

    public async Task<ToolRun> CheckCopiedAsync(string target, IReadOnlyDictionary<string, string>? environment = null)
    {
        // The working directory is the target, which lies inside the repository root whether or not the temp root is a git
        // repository: the build plan refuses a working directory under the real $HOME that is neither inside the repository nor
        // inside the run directory (#1043), and the temp root itself is neither when git is absent (the root falls back to the
        // target's directory). A file target (a .slnx, .slnf or project file) runs from its own directory.
        string sarifPath = Path.Combine(Root, "out", "check.sarif");
        string targetPath = Path.Combine(Root, target);
        string workingDirectory = Directory.Exists(targetPath) ? targetPath : Path.GetDirectoryName(targetPath)!;
        ToolRun run = await RunAsync(["check", "--full", targetPath, "--output", sarifPath], environment ?? Policy.Environment, workingDirectory: workingDirectory);
        return LoadSarif(run, sarifPath);
    }

    public void CopyFixture(string fixture, string destinationName) =>
        CopyDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", fixture), Path.Combine(Root, destinationName));

    public void WriteFile(string relativePath, string content)
    {
        string full = Path.Combine(Root, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    // Puts the markup before the closing tag of the project file (a copy under the temp root, never a tracked file).
    public void InsertIntoProject(string relativePath, string markup)
    {
        string full = Path.Combine(Root, relativePath);
        string text = File.ReadAllText(full);
        File.WriteAllText(full, text.Replace("</Project>", markup + "\n</Project>", StringComparison.Ordinal));
    }

    // Makes the temp root a git repository, as every real repository is. Without git the repository root falls back to the target's
    // directory, and the sandboxed build (decision 0009: a closed /tmp, only the repository root writable) would not see a sibling
    // project that the target references.
    public async Task CommitFixtureAsync()
    {
        await Git.InitAsync(Root);
        _ = await Git.RunAsync(Root, "add", "-A");
        _ = await Git.RunAsync(Root, "commit", "-q", "-m", "fixture");
    }

    // The Roslyn directory of the SDK dotnet effectively uses in this repository: `dotnet --version`, run at the repository
    // root, applies global.json with its rollForward the way every build does, so the lookup survives an auto-update that
    // removed the pinned patch (global.json's literal sdk.version does not).
    public static async Task<string> SdkRoslynDirectoryAsync()
    {
        string dotnetRoot = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(FindRepositoryRoot(), ["--version"]);
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(
            startInfo, "dotnet --version", TierTimeout.CommandBound, TestContext.Current.CancellationToken);
        Assert.True(
            exitCode is 0,
            string.Create(CultureInfo.InvariantCulture, $"dotnet --version failed ({exitCode}): {error}"));
        string roslyn = Path.Combine(dotnetRoot, "sdk", output.Trim(), "Roslyn");
        Assert.True(Directory.Exists(roslyn), "The audited SDK's Roslyn directory is missing: " + roslyn);
        return roslyn;
    }

    public static string[] NotificationIds(ToolRun run) =>
        [.. Notifications(run.Sarif).Select(n => (string?)n["descriptor"]!["id"]).OfType<string>().Order(StringComparer.Ordinal)];

    public static string NotificationText(ToolRun run, string id)
    {
        JsonNode[] matches = [.. Notifications(run.Sarif).Where(n => (string?)n["descriptor"]!["id"] == id)];
        Assert.True(matches.Length is 1, $"expected one {id} notification, found {matches.Length}: " + string.Join('\n', Notifications(run.Sarif).Select(n => n.ToJsonString())) + "\n" + run.Describe());
        return (string?)matches[0]["message"]!["text"] ?? string.Empty;
    }

    public static int StartLine(JsonNode result) =>
        (int)result["locations"]![0]!["physicalLocation"]!["region"]!["startLine"]!;

    internal static void AssertSingleAt(ToolRun run, string ruleId, string expectedUri, int line, string message)
    {
        JsonNode[] matches = [.. ResultsOf(run, ruleId).Where(r => string.Equals((string?)r["message"]!["text"], message, StringComparison.Ordinal))];
        Assert.True(
            matches.Length is 1,
            string.Create(CultureInfo.InvariantCulture, $"expected one {ruleId} result '{message}', found {matches.Length}.") + Environment.NewLine + run.Describe());
        JsonNode result = matches[0];
        string uri = (string?)result["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"] ?? string.Empty;
        Assert.Equal(expectedUri, uri);
        Assert.Equal(line, StartLine(result));
        Assert.Equal(message, (string?)result["message"]!["text"]);
    }

    // Takes the package away from the temp repository: the project is then built the way a repository without the policy is.
    public void RemovePolicy()
    {
        File.WriteAllText(Path.Combine(Root, "Directory.Build.props"), "<Project />");
        File.Delete(Path.Combine(Root, "NuGet.config"));
    }
}
