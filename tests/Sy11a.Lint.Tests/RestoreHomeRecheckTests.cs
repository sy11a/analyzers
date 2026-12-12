using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The restore's rechecks before a reused plan (RestoreHomeBinds.RecheckBeforeRetry, RecheckBeforeNextGraphRead), over a
/// prepared fixture home and the restore plan made from it before any swap: since #1506 the rechecks take the plan they
/// recheck, so these rows plan the restore too. Moved here from RestoreHomeBindsTests (the #1415 throwaway-spelling rows and
/// the #1389 packages-root row) to keep each class under the coupling ceiling; the rows are unchanged but for the plan.
/// #1415: the restore binds every throwaway writable by its source's spelling
/// (<c>--bind &lt;tempRoot&gt;/restore-home/&lt;x&gt; $HOME/&lt;x&gt;</c>), and the throwaway tree lies under the run's temp
/// root, which the sandboxed code may reach writable. The first restore may swap a source for a link to real home state
/// (here a fake <c>$HOME/.ssh</c>) and fail on purpose; the retry, or the next graph read, would bind that directory
/// writable at the $HOME path. So the throwaway root, each throwaway source and the warm http-cache's empty fallback
/// throwaway must resolve as spelled when Prepare makes them and before every reused restore plan, after the earlier
/// refusals, which keep their messages. The swap is done on the host, the way the first restore's code would. The process
/// HOME is pointed at the fixture home, so the class runs in RestoreHomeBindsTests' serial collection.
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
public sealed class RestoreHomeRecheckTests : IDisposable
{
    private const string TheThrowawaySource = "throwaway source";

    private const string TheHttpCacheThrowaway = "http-cache throwaway";

    private const string TheThrowawayRoot = "throwaway root";

    private const string BeforeTheRetry = "retry";

    private const string BeforeTheNextGraphRead = "next graph read";

    private const string ThrowawayRootWhat = RestoreHomeBindsTests.ThrowawayRootWhat;

    private const string Dotnet = ".dotnet";

    private const string Nuget = ".nuget";

    private const string HttpCache = ".local/share/NuGet";

    private readonly string _root = RestoreHomeBindsTests.ShortRoot();

    private readonly string _home;

    private readonly string _runDirectory;

    private readonly string _packages;

    private readonly string _repository;

    public RestoreHomeRecheckTests()
    {
        _home = Folder("home");
        _runDirectory = Folder("run");
        _packages = Folder("packages");
        _repository = Folder("repo");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // A folder `name` directly under the fixture root, created.
    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    // The warm .dotnet (the CLI's first-use marker) and the warm http-cache of the fixture home.
    private void WarmDotnet() => WriteFile(Path.Combine(_home, Dotnet, "10.0.106.dotnetFirstUseSentinel"), "sentinel");

    private void WarmHttpCache() => _ = Directory.CreateDirectory(Path.Combine(_home, HttpCache, "http-cache"));

    private static void WriteFile(string path, string content) => RestoreHomeBindsTests.WriteFile(path, content);

    private BuildRequest Request(string? packagesRoot = null, string? tempRoot = null) =>
        RestoreHomeBindsTests.RestoreRequest(_repository, packagesRoot ?? _packages, tempRoot: tempRoot);

    private static void AssertThrowawayRefusal(BuildSandboxException exception, string resolves, bool root, bool planTime) =>
        RestoreHomeBindsTests.AssertThrowawayRefusal(exception, resolves, root, planTime);

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the restore sandbox's $HOME is Linux only.");

    // #1415, row (a): the plan is made over a home whose .dotnet and http-cache are warm, so it holds the .nuget throwaway
    // bind, the http-cache's empty fallback throwaway (no bwrap is handed in, so no overlay) and the throwaway root. Between
    // the attempts one of them is swapped for a link to $HOME/.ssh; both rechecks refuse the reused plan, naming the
    // spelling, where it resolves now, the TMPDIR remedy and #1415.
    [Theory]
    [InlineData(TheThrowawaySource, BeforeTheRetry)]
    [InlineData(TheThrowawaySource, BeforeTheNextGraphRead)]
    [InlineData(TheHttpCacheThrowaway, BeforeTheRetry)]
    [InlineData(TheHttpCacheThrowaway, BeforeTheNextGraphRead)]
    [InlineData(TheThrowawayRoot, BeforeTheRetry)]
    [InlineData(TheThrowawayRoot, BeforeTheNextGraphRead)]
    public void TheRestoreRechecks_AThrowawaySwappedForALinkToHomeState_AreRefused(string swapped, string recheck)
    {
        RequireLinux();
        (BuildRequest request, RestoreHome home, BuildSandbox plan) = PrepareThrowawayPlan();
        string secrets = FakeSecretDirectory();
        ThrowawayBind nuget = Assert.Single(home.ThrowawayBinds);
        ThrowawayBind httpCache = Assert.IsType<ThrowawayBind>(home.HttpCacheThrowaway);
        Assert.Equal(Path.Combine(_home, Nuget), nuget.Destination);
        Assert.Equal(Path.Combine(_home, HttpCache, "http-cache"), httpCache.Destination);
        (string spelled, string what) = swapped switch
        {
            TheThrowawaySource => (nuget.Source, $"the throwaway source for {nuget.Destination}"),
            TheHttpCacheThrowaway => (httpCache.Source, $"the http-cache throwaway source for {httpCache.Destination}"),
            _ => (Assert.IsType<string>(home.ThrowawayRoot), ThrowawayRootWhat),
        };
        SwapForALinkTo(spelled, secrets);

        BuildSandboxException exception = RecheckRefused(recheck, request, home, plan);

        AssertThrowawayRefusal(
            exception,
            $"{what} {spelled} resolves to {PathHelper.ResolveFinal(secrets)}, not to its own spelling",
            root: swapped is TheThrowawayRoot,
            planTime: false);
    }

    // #1415, the review's row: an ANCESTOR of the temp root (<root>/anc above <root>/anc/tmproot) is swapped for a link
    // after Prepare, to a copy of itself, so every throwaway still exists and the earlier refusals see nothing amiss. The
    // throwaway root no longer resolves as spelled, and both rechecks refuse the reused plan with the root's own wording
    // and the recheck's remedy.
    [Theory]
    [InlineData(BeforeTheRetry)]
    [InlineData(BeforeTheNextGraphRead)]
    public void TheRestoreRechecks_AnAncestorOfTheTempRootSwappedForALink_AreRefused(string recheck)
    {
        RequireLinux();
        (BuildRequest request, RestoreHome home, BuildSandbox plan) = PrepareThrowawayPlan(tempRootRelative: Path.Combine("anc", "tmproot"));
        string throwawayRoot = Assert.IsType<string>(home.ThrowawayRoot);
        string ancestor = Path.Combine(_root, "anc");
        SwapForALinkTo(ancestor, ancestor + ".moved");

        BuildSandboxException exception = RecheckRefused(recheck, request, home, plan);

        string realThrowawayRoot = Path.Combine(PathHelper.ResolveFinal(ancestor + ".moved")!, "tmproot", "restore-home");
        AssertThrowawayRefusal(
            exception,
            $"{ThrowawayRootWhat} {throwawayRoot} resolves to {realThrowawayRoot}, not to its own spelling",
            root: true,
            planTime: false);
    }

    // #1415, the review's control: the rechecks hold the throwaways' own spellings, not their contents. A file link and a
    // directory link INSIDE the .nuget throwaway (the restore writes there freely) are no refusal at either recheck.
    [Theory]
    [InlineData(BeforeTheRetry)]
    [InlineData(BeforeTheNextGraphRead)]
    public void TheRestoreRechecks_ALinkInsideAThrowaway_IsNotRefused(string recheck)
    {
        RequireLinux();
        (BuildRequest request, RestoreHome home, BuildSandbox plan) = PrepareThrowawayPlan();
        ThrowawayBind nuget = Assert.Single(home.ThrowawayBinds);
        string outsideFile = Path.Combine(_root, "outside-config", "NuGet.Config");
        WriteFile(outsideFile, "<configuration />");
        string fileLink = File.CreateSymbolicLink(Path.Combine(nuget.Source, "NuGet.Config"), outsideFile).FullName;
        string directoryLink = Directory.CreateSymbolicLink(Path.Combine(nuget.Source, "linked"), Path.GetDirectoryName(outsideFile)!).FullName;
        Assert.NotNull(new FileInfo(fileLink).LinkTarget);
        Assert.NotNull(new DirectoryInfo(directoryLink).LinkTarget);

        Exception? refusal = Record.Exception(() => Recheck(recheck, request, home, plan));

        Assert.Null(refusal);
    }

    // #1415, row (b): Prepare creates the throwaway sources itself, under a throwaway root that must not exist yet (#962), so
    // no source can already be a link when it runs. What can be arranged at plan time is a temp root handed in through a
    // link (<root>/tl -> <root>/tlreal): every throwaway it makes then resolves elsewhere, and Prepare refuses the plan,
    // naming the throwaway root, before any sandbox binds it.
    [Fact]
    public void Prepare_ATempRootReachedThroughALink_RefusesTheThrowawayRoot()
    {
        RequireLinux();
        WarmDotnet();
        WarmHttpCache();
        string realTempRoot = Directory.CreateDirectory(Path.Combine(_root, "tlreal")).FullName;
        string tempRoot = Directory.CreateSymbolicLink(Path.Combine(_root, "tl"), realTempRoot).FullName;
        BuildRequest request = Request(tempRoot: tempRoot);
        using EnvironmentScope scope = new(("HOME", _home), ("XDG_CACHE_HOME", null), ("XDG_RUNTIME_DIR", null));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(() => RestoreHomeBinds.Prepare(request, tempRoot, _runDirectory));

        string throwawayRoot = Path.Combine(tempRoot, "restore-home");
        AssertThrowawayRefusal(
            exception,
            $"{ThrowawayRootWhat} {throwawayRoot} resolves to {Path.Combine(PathHelper.ResolveFinal(realTempRoot)!, "restore-home")}, not to its own spelling",
            root: true,
            planTime: true);
        Assert.False(Directory.Exists(Path.Combine(realTempRoot, "restore-home")), "the throwaway tree was made before the refusal");
    }

    // #1415, row (c), the first control: the same plan, untouched, passes both rechecks, and so does a fully cold plan (the
    // three throwaway binds, no http-cache throwaway).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheRestoreRechecks_AnUntouchedThrowawayPlan_Pass(bool warmHttpCache)
    {
        RequireLinux();
        (BuildRequest request, RestoreHome home, BuildSandbox plan) = PrepareThrowawayPlan(warmHttpCache);
        _ = FakeSecretDirectory();

        Recheck(BeforeTheRetry, request, home, plan);
        Recheck(BeforeTheNextGraphRead, request, home, plan);

        Assert.NotNull(home.ThrowawayRoot);
        Assert.Equal(warmHttpCache, home.HttpCacheThrowaway is not null);
        Assert.Equal(warmHttpCache ? 1 : 3, home.ThrowawayBinds.Count);
    }

    // #1415, row (c), the second control: a throwaway source is swapped for a link to $HOME/.ssh AND the outside-$HOME
    // packages root is swapped for a link to the directory holding the run's temp root. The temp root's placement refusal
    // (#1379) runs first, so both rechecks refuse with its message, not the throwaway's.
    [Theory]
    [InlineData(BeforeTheRetry)]
    [InlineData(BeforeTheNextGraphRead)]
    public void TheRestoreRechecks_AnEarlierRefusal_KeepsItsOwnMessage(string recheck)
    {
        RequireLinux();
        (BuildRequest request, RestoreHome home, BuildSandbox plan) = PrepareThrowawayPlan();
        SwapForALinkTo(Assert.Single(home.ThrowawayBinds).Source, FakeSecretDirectory());
        SwapForALinkTo(_packages, _root);

        BuildSandboxException exception = RecheckRefused(recheck, request, home, plan);
        string prefix = recheck is BeforeTheRetry ? "before the restore's retry: " : "before the next graph read: ";
        Assert.StartsWith(
            $"{prefix}the run's temp root {request.TempRoot} is or lies under the packages root {_packages}, a root the restore or build sandbox may bind writable;",
            exception.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("#1415", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("throwaway source", exception.Message, StringComparison.Ordinal);
    }

    // The plan of the #1415 rows: the temp root <root>/tmproot, the run directory beside it, the packages root
    // <root>/packages outside $HOME; .dotnet warm, .nuget cold (its throwaway bind), the http-cache warm (its empty
    // fallback throwaway: no bwrap is handed in) or cold (a third throwaway bind). The restore plan over that home is made
    // too, before any swap: the rechecks take the plan they recheck (#1506).
    private (BuildRequest Request, RestoreHome Home, BuildSandbox Plan) PrepareThrowawayPlan(bool warmHttpCache = true, string tempRootRelative = "tmproot")
    {
        if (warmHttpCache)
        {
            WarmDotnet();
            WarmHttpCache();
        }

        string tempRoot = Directory.CreateDirectory(Path.Combine(_root, tempRootRelative)).FullName;
        BuildRequest request = Request(tempRoot: tempRoot);
        using EnvironmentScope scope = new(("HOME", _home), ("XDG_CACHE_HOME", null), ("XDG_RUNTIME_DIR", null));
        RestoreHome home = RestoreHomeBinds.Prepare(request, tempRoot, _runDirectory);
        return (request, home, PlanRestore(request, home));
    }

    // The restore plan of `request` over `home`, the plan the rechecks reuse (#1506: they take it).
    private BuildSandbox PlanRestore(BuildRequest request, RestoreHome home)
        => BuildSandboxPlan.ForRestore(request, _runDirectory, "/usr/bin/bwrap", AnyRestoreNetwork.Programs, home);

    // A fake real-home secret directory, $HOME/.ssh with a key file in it.
    private string FakeSecretDirectory()
    {
        string secrets = Path.Combine(_home, ".ssh");
        WriteFile(Path.Combine(secrets, "id_ed25519"), "not a key");
        return secrets;
    }

    // What the first restore's code does, done on the host: the directory moves aside and a link to `target` takes its place.
    private static void SwapForALinkTo(string directory, string target)
    {
        Directory.Move(directory, directory + ".moved");
        _ = Directory.CreateSymbolicLink(directory, target);
    }

    // The recheck refuses: its message starts with the recheck's own prefix; answers the refusal.
    private BuildSandboxException RecheckRefused(string recheck, BuildRequest request, RestoreHome home, BuildSandbox plan)
    {
        Exception? refusal = Record.Exception(() => Recheck(recheck, request, home, plan));
        BuildSandboxException exception = Assert.IsType<BuildSandboxException>(refusal);
        Assert.StartsWith(recheck is BeforeTheRetry ? "before the restore's retry: " : "before the next graph read: ", exception.Message, StringComparison.Ordinal);
        return exception;
    }

    private void Recheck(string recheck, BuildRequest request, RestoreHome home, BuildSandbox plan)
    {
        using EnvironmentScope scope = new(("HOME", _home), ("XDG_CACHE_HOME", null), ("XDG_RUNTIME_DIR", null));
        if (recheck is BeforeTheRetry)
        {
            RestoreHomeBinds.RecheckBeforeRetry(request, _runDirectory, home, plan);
        }
        else
        {
            RestoreHomeBinds.RecheckBeforeNextGraphRead(request, _runDirectory, home, plan);
        }
    }

    // #1389: RecheckBeforeRetry. The packages root <root>/ci/pk, a real directory outside $HOME, passes Prepare (#1409: a
    // root reached through a link is refused at plan time, so the root is real when the plan is made); between the
    // attempts it is swapped (`repoint`) for a link into $HOME/.local or into the repository, and the recheck refuses the
    // retry with the refusal Prepare would have given, prefixed; an unchanged root passes the recheck.
    [Theory]
    [InlineData("none")]
    [InlineData("home")]
    [InlineData("repository")]
    public void RecheckBeforeRetry_RefusesAPackagesRootSwappedBetweenTheAttempts(string repoint)
    {
        RequireLinux();
        _ = Directory.CreateDirectory(Path.Combine(_home, ".local", "bin"));
        string candidate = Directory.CreateDirectory(Path.Combine(_root, "ci", "pk")).FullName;
        string tempRoot = Directory.CreateDirectory(Path.Combine(_root, "tmproot")).FullName;
        BuildRequest request = Request(candidate, tempRoot: tempRoot);
        using EnvironmentScope scope = new(("HOME", _home), ("XDG_CACHE_HOME", null), ("XDG_RUNTIME_DIR", null));
        RestoreHome home = RestoreHomeBinds.Prepare(request, tempRoot, _runDirectory);
        BuildSandbox plan = PlanRestore(request, home);
        if (repoint is not "none")
        {
            // The restore plan made its gate id placeholders in the root (#1506); the swap moves them away with it.
            Directory.Delete(candidate, recursive: true);
            string target = repoint is "home" ? Path.Combine(_home, ".local") : Directory.CreateDirectory(Path.Combine(_repository, "pk")).FullName;
            _ = Directory.CreateSymbolicLink(candidate, target);
        }

        Exception? refusal = Record.Exception(() => RestoreHomeBinds.RecheckBeforeRetry(request, _runDirectory, home, plan));

        if (repoint is "none")
        {
            Assert.Null(refusal);
            return;
        }

        BuildSandboxException exception = Assert.IsType<BuildSandboxException>(refusal);
        string expected = repoint is "home"
            ? $"before the restore's retry: the packages root {candidate} is spelled outside $HOME {_home} but resolves to {Path.Combine(PathHelper.ResolveFinal(_home)!, ".local")}, at, under or over the real $HOME"
            : $"before the restore's retry: the packages root {candidate} is spelled outside $HOME but resolves to {PathHelper.ResolveFinal(candidate)}, which is or lies under the repository {_repository}";
        Assert.StartsWith(expected, exception.Message, StringComparison.Ordinal);
        Assert.EndsWith("so the retry is refused (decision 0009, #1389)", exception.Message, StringComparison.Ordinal);
        _ = Assert.IsType<BuildSandboxException>(exception.InnerException);
    }
}
