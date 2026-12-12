using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1506 (a review MAJOR) in a real bwrap: a gate store outside the fixture <c>$HOME</c> whose
/// <c>sy11a.lint</c> folder is bound read-only. The read-only bind stops writes inside the folder, but rename(2) of an
/// ancestor of a mount point is allowed, so without the store pinned the sandboxed code moves the store away (mv store
/// store.old) and then the folder above it (mv parent parent.x), and the next gate run would find whatever is
/// planted at the old spelling. With <see cref="BuildSandbox.GateStores"/> naming the store, each folder from the first below
/// / down to the store is a mount point of its own (GateStoreAncestorBinds; inside a writable root again after the writable
/// binds, GateStoreWritableRootBinds), so both moves fail with EBUSY and the host tree is unchanged. Two placements: reached
/// through the <c>--dev-bind / /</c> seed only (<c>seed</c>), and strictly inside the writable working directory
/// (<c>writable</c>). The control rows (no GateStores) show the attack works where the store is not pinned, so the pinned rows
/// cannot pass on a kernel that refuses the moves anyway. The fixture lies in the TMPDIR-based temp root (local-ci:
/// ~/.cache/sy11a-ci/tmp); a temp root under /tmp or /run, which the sandbox closes, skips the rows. Skips on a host without a
/// trusted, working bwrap, as the neighbouring real-bwrap rows do. Vacuity: the pinned rows fail on the commit before "#1506
/// review MAJOR" (no GateStores member, compile level; behaviourally both moves succeed there, as in the control rows).
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BuildSandboxGateStoreBwrapTests : IDisposable
{
    // `mv src dst` for each pair of arguments; one `moved <src>` or `refused <src>: <error>` line per pair. Shared with the arch
    // tool plans' rename row (ToolPlanGateStoresTests, #1508).
    internal const string MoveScript = "while [ $# -ge 2 ]; do if out=$( (mv \"$1\" \"$2\") 2>&1 ); then echo \"moved $1\"; else echo \"refused $1: $out\"; fi; shift 2; done";

    private readonly string _root = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-gate-store-").FullName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // The attack in a real bwrap over the fixture home, `work` bound writable and the working directory, the store's
    // sy11a.lint bound read-only and the store pinned when `pinned`: moves the store, then its parent; answers the lines.
    private async Task<string[]> MoveStoreAndParentAsync(string placement, bool pinned)
    {
        Assert.SkipWhen(
            PathHelper.EqualsOrUnder(_root, "/tmp", StringComparison.Ordinal) || PathHelper.EqualsOrUnder(_root, "/run", StringComparison.Ordinal),
            "the temp root lies under /tmp or /run, which the sandbox closes; set TMPDIR elsewhere (local-ci does)");
        string bubblewrap = await ToolPlanFixture.BubblewrapOrSkipAsync(_root, Token);
        string home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        string work = Directory.CreateDirectory(Path.Combine(_root, "work")).FullName;
        string store = StoreOf(placement);
        string gateId = Directory.CreateDirectory(Path.Combine(store, "sy11a.lint")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(gateId, "1.2.3", "tools"));
        string parent = Path.GetDirectoryName(store)!;
        BuildSandbox sandbox = new([gateId], [work], bubblewrap, new RestoreHome(home, []), GateStores: pinned ? [store] : null);

        return await SandboxAttacks.RunInBwrapAsync(sandbox, work, MoveScript, [store, store + ".old", parent, parent + ".x"], Token);
    }

    // The store of a placement: reached through the seed only, or strictly inside the writable working directory.
    private string StoreOf(string placement)
        => placement is "seed" ? Path.Combine(_root, "stores", "nuget") : Path.Combine(_root, "work", "a", "nuget");

    [Theory]
    [InlineData("seed")]
    [InlineData("writable")]
    public async Task InABuildSandbox_APinnedGateStoreAndItsParent_CannotBeMovedAwayAsync(string placement)
    {
        string[] lines = await MoveStoreAndParentAsync(placement, pinned: true);

        string store = StoreOf(placement);
        AssertBothMovesRefused(lines, store, Path.GetDirectoryName(store)!);
        Assert.True(Directory.Exists(Path.Combine(store, "sy11a.lint", "1.2.3", "tools")), "the store left its spelling on the host");
    }

    // The lines of MoveScript over `store` and then `parent`: the move of the store failed with `storeError` (EBUSY, a pinned
    // mount point, by default; SandboxAttacks.ReadOnly where its parent is bound read-only whole, #1510: EROFS refuses the
    // rename before the mount point is looked at), the move of the parent with EBUSY, and neither left the host's tree.
    // Shared with the arch tool plans' rename row (ToolPlanGateStoresTests, #1508).
    internal static void AssertBothMovesRefused(string[] lines, string store, string parent, string storeError = SandboxAttacks.Busy)
    {
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("refused " + store + ": ", lines[0], StringComparison.Ordinal);
        Assert.EndsWith(storeError, lines[0], StringComparison.Ordinal);
        Assert.StartsWith("refused " + parent + ": ", lines[1], StringComparison.Ordinal);
        Assert.EndsWith(SandboxAttacks.Busy, lines[1], StringComparison.Ordinal);
        Assert.False(Path.Exists(store + ".old"));
        Assert.False(Path.Exists(parent + ".x"));
    }

    // The control: the same sandbox with no gate store named lets the sandboxed code move the store and its parent away on
    // the host, the read-only bind of sy11a.lint notwithstanding.
    [Theory]
    [InlineData("seed")]
    [InlineData("writable")]
    public async Task InABuildSandbox_AnUnpinnedGateStore_IsMovedAwayAsync(string placement)
    {
        string[] lines = await MoveStoreAndParentAsync(placement, pinned: false);

        string store = StoreOf(placement);
        string parent = Path.GetDirectoryName(store)!;
        Assert.Equal(["moved " + store, "moved " + parent], lines);
        Assert.False(Path.Exists(store));
        Assert.True(Directory.Exists(Path.Combine(parent + ".x", Path.GetFileName(store) + ".old", "sy11a.lint")));
    }
}
