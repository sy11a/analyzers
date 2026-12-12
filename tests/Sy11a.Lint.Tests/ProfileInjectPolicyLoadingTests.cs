using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.InjectRepoOps;

namespace Sy11a.Lint.Tests;

/// <summary>
/// What the compiler is actually given in profile mode (0006 R-023, step 2 round 9): the analyzers of all five policy packages
/// come from the verified copy under the run's <c>policy</c> directory, and exactly one <c>Sy11a.Analyzers.globalconfig</c> reaches
/// it, the copy's. A target of the repository's own Directory.Build.targets records the inputs of the Csc task after CoreCompile.
/// </summary>
public sealed class ProfileInjectPolicyLoadingTests : IClassFixture<ProfileRepoFixture>, IAsyncLifetime
{
    private const string Guarded = "CA1031";

    private readonly ProfileRepoFixture _repo;

    public ProfileInjectPolicyLoadingTests(ProfileRepoFixture repo)
        => _repo = repo;

    public async ValueTask InitializeAsync()
    {
        await _repo.ResetAsync();
        CleanWorkspace(_repo);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string[] PolicyPackageIds()
    {
        PolicyClosure closure = PolicyClosure.ReadFromAssembly(typeof(InjectFileWriter).Assembly)
            ?? throw Xunit.Sdk.FailException.ForFailure("Sy11a.Lint.dll embeds no policy closure.");
        string[] ids = [.. closure.Packages.Select(p => p.Id.ToLowerInvariant())];
        Assert.Equal(5, ids.Length);
        return ids;
    }

    private static string[] Values(string[] probe, string kind) =>
        [.. probe.Where(l => l.StartsWith(kind + "|", StringComparison.Ordinal)).Select(l => l[(kind.Length + 1)..])];

    private static bool InPolicyCopy(string path, string id) =>
        path.Contains($"/policy/{id}/", StringComparison.OrdinalIgnoreCase);

    // A catch of the general exception type: CA1031 is off in the SDK's defaults and an error only in the policy's globalconfig;
    // its effect is warn (0006 step 4), so the finding is a warning on the change.
    private int AddGuardedMethod()
    {
        return AddToLegacy(
            _repo,
            "    internal int Guarded()",
            "    {",
            "        try",
            "        {",
            "            return int.Parse(\"1\");",
            "        }",
            "        catch (System.Exception)",
            "        {",
            "            return 0;",
            "        }",
            "    }");
    }

    private static void AssertTheFivePackagesLoadFromThePolicyCopy(string[] analyzers)
    {
        string[] ids = PolicyPackageIds();
        foreach (string id in ids)
        {
            Assert.True(analyzers.Any(a => InPolicyCopy(a, id)), $"no analyzer of {id} is loaded from the policy copy:{Environment.NewLine}{string.Join(Environment.NewLine, analyzers)}");
            string[] elsewhere = [.. analyzers.Where(a => a.Contains($"/{id}/", StringComparison.OrdinalIgnoreCase) && !InPolicyCopy(a, id))];
            Assert.True(elsewhere.Length is 0, $"analyzers of {id} are loaded from outside the policy copy:{Environment.NewLine}{string.Join(Environment.NewLine, elsewhere)}");
        }
    }

    // The compiler gets the DEMOTED copy of the production globalconfig (from <tempRoot>/demoted/, not the verified copy under
    // /policy/), exactly one of it, and for these non-test projects no TestProjects globalconfig.
    private static void AssertTheDemotedMainConfigIsTheOnlyPolicyConfig(string[] configs)
    {
        string main = Assert.Single(configs, c => c.EndsWith("/Sy11a.Analyzers.globalconfig", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("/demoted/", main, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/policy/", main, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(configs, c => c.EndsWith("Sy11a.Analyzers.TestProjects.globalconfig", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WithoutAReference_TheCompilerGetsTheFivePackagesFromThePolicyCopyAndTheDemotedGlobalConfigAsync()
    {
        await PrepareBaseAsync(_repo, BareProps, ("Directory.Build.targets", ProbeTargets()));
        int line = AddGuardedMethod();

        ProfileRun run = await _repo.CheckAsync();

        string[] probe = ReadProbe(_repo, "App");
        AssertTheFivePackagesLoadFromThePolicyCopy(Values(probe, "analyzer"));
        string[] configs = Values(probe, "config");
        AssertTheDemotedMainConfigIsTheOnlyPolicyConfig(configs);
        _ = Assert.Single(configs, c => c.EndsWith("/sy11a.inject.globalconfig", StringComparison.Ordinal));
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is Guarded && ProfileRun.PathOf(f) is Legacy && ProfileRun.LineOf(f) >= line);
        Assert.Empty(run.Problems);
    }

    [Fact]
    public async Task WithAReference_TheDemotedGlobalConfigReplacesTheRepositorysSameNamedOneAsync()
    {
        await PrepareBaseAsync(_repo, _repo.Read("Directory.Build.props"), ("Directory.Build.targets", ProbeTargets()));
        int line = AddGuardedMethod();

        ProfileRun run = await _repo.CheckAsync();

        string[] probe = ReadProbe(_repo, "App");
        string[] configs = Values(probe, "config");
        AssertTheDemotedMainConfigIsTheOnlyPolicyConfig(configs);
        AssertTheFivePackagesLoadFromThePolicyCopy(Values(probe, "analyzer"));
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is Guarded && ProfileRun.PathOf(f) is Legacy && ProfileRun.LineOf(f) >= line);
        Assert.Empty(run.Problems);
    }
}
