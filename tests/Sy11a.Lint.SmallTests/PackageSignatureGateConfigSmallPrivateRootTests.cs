using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1064, the small-tier rows of CreatePrivateRoot: the branches of the candidate loop (create, resolve, inside the
/// repository, the chain, the first refusal kept over the run tree, the success), driven through the create, resolve, delete
/// and stat seams of GateNuGetConfig. A small row may not set the environment, so the cache root is the one the host answers
/// (ToolDownload.CacheRoot, the same call the gate makes) and no row creates a directory there: the create seam answers and
/// the resolve seam names the directory. A host with a runtime directory has a second candidate, and every row asserts what
/// holds with one candidate and with two.
/// </summary>
[UnsupportedOSPlatform("windows")]
[Collection(GateSeamScope.CollectionName)]
public sealed class PackageSignatureGateConfigSmallPrivateRootTests : IDisposable
{
    private const string Purpose = "probe";
    private const string Fix = "point XDG_CACHE_HOME at a private directory the gate's user owns";

    private readonly GateSeamScope _scope = new();
    private readonly List<string> _deleted = [];

    public void Dispose() => _scope.Dispose();

    private static string CacheBase => Path.Combine(ToolDownload.CacheRoot(), "sy11a-lint");

    // The repository the rows hand over stands apart from every directory the rows name.
    private static string Repository => "/sy11a-small-repository-that-is-not-there";

    private void RecordDeletes() => GateNuGetConfig.DeleteDirectory = path => _deleted.Add(path);

    [Fact]
    public void CreatePrivateRoot_TheBaseCannotBeCreated_RefusesNamingTheBaseAndTheFix()
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        GateNuGetConfig.CreateDirectory = _ => false;

        (string? root, string? refusal) = GateNuGetConfig.CreatePrivateRoot(Purpose, Repository);

        Assert.Null(root);
        Assert.Contains($"{CacheBase} could not be created", refusal, StringComparison.Ordinal);
        Assert.Contains(Fix, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void CreatePrivateRoot_ThePrivateDirectoryItselfCannotBeCreated_RefusesWithTheSameShape()
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        GateNuGetConfig.CreateDirectory = path => !Path.GetFileName(path).StartsWith(Purpose + "-", StringComparison.Ordinal);

        (string? root, string? refusal) = GateNuGetConfig.CreatePrivateRoot(Purpose, Repository);

        Assert.Null(root);
        Assert.Contains($"{CacheBase} could not be created", refusal, StringComparison.Ordinal);
        Assert.Contains(Fix, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void CreatePrivateRoot_TheRootCannotBeResolved_RefusesNamingTheLinkTroubleAndDeletesTheRoot()
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        GateNuGetConfig.CreateDirectory = _ => true;
        GateNuGetConfig.ResolvePath = _ => null;
        RecordDeletes();

        (string? root, string? refusal) = GateNuGetConfig.CreatePrivateRoot(Purpose, Repository);

        Assert.Null(root);
        Assert.Contains("cannot be resolved (a link cycle, a chain of more than 40 links, or access denied on a link)", refusal, StringComparison.Ordinal);
        Assert.StartsWith(CacheBase + "/" + Purpose + "-", _deleted[0], StringComparison.Ordinal);
        Assert.Contains(_deleted[0], refusal, StringComparison.Ordinal);
    }

    // Inside the repository is final: the next candidate is not tried, because the verdict is about the repository and not
    // about the candidate - so exactly one root is deleted, on a host with a second candidate as on one without.
    [Fact]
    public void CreatePrivateRoot_TheRootStandsInsideTheRepository_IsRefusedAtOnceAndTheRootDeleted()
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        GateNuGetConfig.CreateDirectory = _ => true;
        GateNuGetConfig.ResolvePath = path => path;
        RecordDeletes();
        string repository = ToolDownload.CacheRoot();

        (string? root, string? refusal) = GateNuGetConfig.CreatePrivateRoot(Purpose, repository);

        Assert.Null(root);
        Assert.Contains($"is inside the repository at {repository}", refusal, StringComparison.Ordinal);
        Assert.Contains("point XDG_CACHE_HOME at a directory outside the repository", refusal, StringComparison.Ordinal);
        string deleted = Assert.Single(_deleted);
        Assert.StartsWith(CacheBase + "/" + Purpose + "-", deleted, StringComparison.Ordinal);
    }

    [Fact]
    public void CreatePrivateRoot_TheChainOfEveryCandidateIsUnsafe_SkipsThemAndRefusesNamingTheFirstDirectory()
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0777);
        GateNuGetConfig.CreateDirectory = _ => true;
        GateNuGetConfig.ResolvePath = path => path;
        RecordDeletes();

        (string? root, string? refusal) = GateNuGetConfig.CreatePrivateRoot(Purpose, Repository);

        Assert.Null(root);
        Assert.Contains("is writable by every account", refusal, StringComparison.Ordinal);
        Assert.Contains($"run 'chmod o-w {_deleted[0]}'", refusal, StringComparison.Ordinal);
        Assert.StartsWith(CacheBase + "/" + Purpose + "-", _deleted[0], StringComparison.Ordinal);
    }

    // The run tree is the last candidate; its own refusal (here: the root cannot be resolved) is the one the first candidate's
    // refusal outranks.
    [Fact]
    public void CreatePrivateRoot_EveryCandidateFailsAndTheRunTreeToo_TheFirstRefusalIsKept()
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        GateNuGetConfig.CreateDirectory = path => !path.StartsWith(CacheBase, StringComparison.Ordinal);
        GateNuGetConfig.ResolvePath = _ => null;
        RecordDeletes();
        const string RunTree = "/sy11a-small-run-tree";

        (string? root, string? refusal) = GateNuGetConfig.CreatePrivateRoot(Purpose, Repository, RunTree);

        Assert.Null(root);
        Assert.Contains($"{CacheBase} could not be created", refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("cannot be resolved", refusal, StringComparison.Ordinal);
        Assert.Contains(_deleted, path => path.StartsWith(RunTree + "/" + Purpose + "-", StringComparison.Ordinal));
    }

    [Fact]
    public void CreatePrivateRoot_TheCandidateIsSafe_AnswersTheResolvedPathUnderTheCandidate()
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        GateNuGetConfig.CreateDirectory = _ => true;
        GateNuGetConfig.ResolvePath = path => path + "-resolved";
        RecordDeletes();

        (string? root, string? refusal) = GateNuGetConfig.CreatePrivateRoot(Purpose, Repository);

        Assert.Null(refusal);
        Assert.NotNull(root);
        Assert.StartsWith(CacheBase + "/" + Purpose + "-", root, StringComparison.Ordinal);
        Assert.EndsWith("-resolved", root, StringComparison.Ordinal);
        Assert.Empty(_deleted);
    }
}
