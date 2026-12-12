using System.Runtime.Versioning;
using static Sy11a.Gate.ProcessTests.UnixTrustModes;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1369 S3-1, #1426, #1389: a host packages root outside <c>$HOME</c> (<see cref="ToolPackages.HostRoot"/>, NuGet's fallback
/// folder of sy11a-arch's restore and load) is held to the lint's checks of such a root (<see cref="HostPackagesRootTrust"/>), in
/// the lint's words, in both tool plans (<see cref="ToolHostPackagesRoot"/>): one inside a writable root of the plan (the
/// repository, the run directory) is refused before anything is created; one whose chain fails the ownership rule (a root every
/// account can write, a parent every account can write without the sticky bit) or, existing, holds an entry every account can
/// write is refused naming the path at fault with the owner and mode found. A root the user owns and only the user (or the
/// user's private group) can write, with entries of the same shape, is bound. The rows build the shapes the runner can make on
/// real directories below the fixture root (user-only, under TMPDIR); an owner of another account is pinned on stated facts in
/// OwnedDirectoryChainTests (small tier). The rows need the host's own "/" chain - in the small tier's user namespace "/" reads
/// as the overflow uid and every walk is refused there - so they live in this tier; the two rows that bind an outside-$HOME root
/// through the decision's seam moved here from the small tier's ToolHostPackagesRootReadOnlyPathsTests for that reason.
/// Vacuity: the refusal rows (<c>AnExistingRootOutsideHomeEveryAccountCanWrite_IsRefusedWithTheTrustWords</c>,
/// <c>ARootOutsideHomeUnderAParentEveryAccountCanWriteWithoutTheStickyBit_IsRefusedNamingTheParent</c>,
/// <c>AnExistingRootOutsideHomeHoldingAnEntryEveryAccountCanWrite_IsRefusedNamingTheEntry</c>,
/// <c>ARootOutsideHomeInsideAWritableRootOfThePlan_IsRefusedWithTheWritableRootWords</c>) fail on the commit before 8f529ae6b,
/// where an existing root was bound whatever its mode and contents, a created one was checked for its own owner and mode only,
/// and a root inside a writable root of the plan was created and bound.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolHostPackagesRootTrustTests : IDisposable
{
    private const string Subject = "the test sandbox";

    private readonly ToolPlanFixture _fixture = new("sy11a-tool-host-trust-");

    private static uint Me => UnixIdentity.EffectiveUserId();

    public void Dispose() => _fixture.Dispose();

    // The plan of the given kind over the fixture's run folder and the host root `root`.
    private BuildSandbox PlanWith(string plan, string root)
        => _fixture.Plan(plan, packages: _fixture.Packages with { HostRoot = root });

    // The plan of the given kind refuses the host root `root`; answers the refusal's message.
    private string Refusal(string plan, string root)
        => Assert.Throws<BuildSandboxException>(() => PlanWith(plan, root)).Message;

    // The lint's #1426 refusal of `root`, for `reason` (the path at fault with its owner and mode).
    private static string TrustRefusal(string root, string reason)
        => $"the packages root {root} outside $HOME cannot be trusted: {reason}; another local account could have made it or could replace it, and seed the packages the gate trusts; use a root your account owns that no other account can write (chmod go-w), under parents that only your account or root own and that others can write only with the sticky bit (as /tmp, /var/tmp), or point NUGET_PACKAGES at a folder under $HOME (#1426)";

    // The decision's seam: what it binds read-only for `configured` under the fixture's home with the writable roots `writable`.
    private string[] Decide(string configured, params string[] writable)
        => ToolHostPackagesRoot.ReadOnlyPaths(configured, _fixture.Home, writable, Subject);

    // ---- the ownership rule over the root and its chain ----

    // An existing root every account can write: another account could seed what the load imports from it.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void AnExistingRootOutsideHomeEveryAccountCanWrite_IsRefusedWithTheTrustWords(string plan)
    {
        string root = _fixture.Folder("host-packages");
        File.SetUnixFileMode(root, EveryAccountCanWrite);

        string message = Refusal(plan, root);

        Assert.Equal(TrustRefusal(root, $"{root} (owner {Me}, mode 777) is writable by every account"), message);
    }

    // A parent every account can write without the sticky bit lets another account rename the root away and put its own in
    // its place: refused, naming the parent - an existing root and one the plan has just made alike (the missing root is made
    // first, then refused, so no sandbox ever reads it).
    [Theory]
    [InlineData(ToolPlanFixture.Restore, true)]
    [InlineData(ToolPlanFixture.Load, true)]
    [InlineData(ToolPlanFixture.Restore, false)]
    [InlineData(ToolPlanFixture.Load, false)]
    public void ARootOutsideHomeUnderAParentEveryAccountCanWriteWithoutTheStickyBit_IsRefusedNamingTheParent(string plan, bool exists)
    {
        string parent = _fixture.Folder("open-parent");
        string root = Path.Combine(parent, "pk");
        if (exists)
        {
            _ = Directory.CreateDirectory(root, UserOnly);
        }

        File.SetUnixFileMode(parent, EveryAccountCanWrite);

        string message = Refusal(plan, root);

        Assert.Equal(
            TrustRefusal(root, $"{parent} (owner {Me}, mode 777) is writable by other accounts and has no sticky bit, so they can rename or replace the entries in it"),
            message);
        Assert.True(Directory.Exists(root), "the refusal of a missing root is the chain check after it was made");
    }

    // The shape of /tmp and /var/tmp: a sticky parent every account can write, holding the user's own 0700 root, existing or
    // just made - bound.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, true)]
    [InlineData(ToolPlanFixture.Load, false)]
    public void AUserOnlyRootOutsideHomeUnderAStickyParentEveryAccountCanWrite_IsBound(string plan, bool exists)
    {
        string parent = _fixture.Folder("sticky-parent");
        string root = Path.Combine(parent, "pk");
        if (exists)
        {
            _ = Directory.CreateDirectory(root, UserOnly);
        }

        File.SetUnixFileMode(parent, EveryAccountCanWrite | UnixFileMode.StickyBit);

        ToolPlanFixture.AssertReadOnly(PlanWith(plan, root), root);
    }

    // The group-write bit of the user's own private group is allowed, as in the lint.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void AnExistingRootOutsideHomeWritableByThePrivateGroup_IsBound(string plan)
    {
        Assert.SkipWhen(TmpEntryOwnership.OwnPrivateGroupId() is null, "the user's primary group is not a private group on this host.");
        string root = _fixture.Folder("host-packages");
        File.SetUnixFileMode(root, GroupCanWrite);

        ToolPlanFixture.AssertReadOnly(PlanWith(plan, root), root);
    }

    // ---- the contents of an existing root ----

    // An existing root whose chain passes but which holds an entry every account can write (seeded while it was open, or an
    // archive extracted with its modes) is refused, naming the first such entry with the owner and mode lstat reads.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, "directory")]
    [InlineData(ToolPlanFixture.Load, "nested file")]
    public void AnExistingRootOutsideHomeHoldingAnEntryEveryAccountCanWrite_IsRefusedNamingTheEntry(string plan, string shape)
    {
        string root = _fixture.Folder("host-packages");
        string entry = _fixture.Folder(Path.Combine("host-packages", "newtonsoft.json", "13.0.3"));
        if (shape is "nested file")
        {
            entry = Path.Combine(entry, "newtonsoft.json.nuspec");
            File.WriteAllText(entry, "<package />");
        }

        File.SetUnixFileMode(entry, EveryAccountCanWrite);

        string message = Refusal(plan, root);

        Assert.Equal(TrustRefusal(root, $"{root} holds an entry another account owns or can write to: {entry} (owner {Me}, mode 777)"), message);
    }

    // An existing root whose entries are the user's own, written with the default modes: bound.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void AnExistingRootOutsideHomeWhoseEntriesAreTheUsersOwn_IsBound(string plan)
    {
        string root = _fixture.Folder("host-packages");
        string package = _fixture.Folder(Path.Combine("host-packages", "newtonsoft.json", "13.0.3"));
        File.WriteAllText(Path.Combine(package, "newtonsoft.json.nuspec"), "<package />");

        ToolPlanFixture.AssertReadOnly(PlanWith(plan, root), root);
    }

    // ---- a root inside a writable root of the plan (#1389) ----

    // Spelled outside $HOME but inside the repository or the run directory, which both plans bind writable: repository code
    // could seed what the load imports from it. Refused in the lint's #1389 words, before the root is created.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, "repository")]
    [InlineData(ToolPlanFixture.Load, "repository")]
    [InlineData(ToolPlanFixture.Restore, "run directory")]
    [InlineData(ToolPlanFixture.Load, "run directory")]
    public void ARootOutsideHomeInsideAWritableRootOfThePlan_IsRefusedWithTheWritableRootWords(string plan, string inside)
    {
        string writable = inside is "repository" ? _fixture.Repository : _fixture.Run;
        string root = Path.Combine(writable, "nuget-packages");

        string message = Refusal(plan, root);

        Assert.Equal(
            $"the packages root {root} is spelled outside $HOME but resolves to {root}, which is or lies under a writable root of the plan {writable}, a root the restore sandbox binds writable; repository code in one restore attempt could swap it for a link into $HOME, and the next bind at that spelling would make the real home state writable; move the packages folder out of a writable root of the plan (decision 0009, #1389)",
            message);
        Assert.False(Directory.Exists(root), "a refused root was created");
    }

    // ---- the decision's seam (moved from the small tier) ----

    // Outside the plan's $HOME, existing: bound read-only by its real path, left as it is.
    [Fact]
    public void AnExistingRootOutsideTheHome_IsBoundByItsRealPath()
    {
        string real = _fixture.Folder("real-pk");

        Assert.Equal(real, Assert.Single(Decide(real, Path.Combine(_fixture.Root, "run-elsewhere"))));
    }

    // Outside the plan's $HOME, missing: created 0700 and bound read-only. A writable root that cannot be resolved (a link
    // cycle) is compared by its spelling, and does not stop the decision.
    [Theory]
    [InlineData("resolvable writable")]
    [InlineData("unresolvable writable")]
    public void AMissingRootOutsideTheHome_IsCreatedOwnerOnly_AndBound(string writable)
    {
        string configured = Path.Combine(_fixture.Root, "pk");
        string root = writable is "resolvable writable" ? _fixture.Folder("run-elsewhere") : PlantLinkCycle();

        Assert.Equal(configured, Assert.Single(Decide(configured, root)));

        Assert.True(Directory.Exists(configured), "the root was not created");
        Assert.Equal(UserOnly, File.GetUnixFileMode(configured));
    }

    // Two links naming each other under the fixture root; answers the first.
    private string PlantLinkCycle()
    {
        string first = _fixture.Link("cycle-a", Path.Combine(_fixture.Root, "cycle-b"));
        _ = _fixture.Link("cycle-b", first);
        return first;
    }
}
