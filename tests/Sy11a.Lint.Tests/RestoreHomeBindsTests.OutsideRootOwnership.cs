using System.Diagnostics;
using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1426: a packages root outside $HOME - existing or just made - is held to the ownership rule over its whole chain before
/// the plan pins it, and an existing one over its contents too: another local account must neither have made it, nor be
/// able to replace it under a parent it can write, nor have seeded an entry in it. A refusal is the TrustFailureException
/// the sandbox stage maps to SY-TRUST, naming the path at fault with the owner and mode found. The rows build the shapes the
/// runner can make on real directories below the fixture root (user-only, under /tmp): a root or entry every account can
/// write, a root writable by a group that is not the user's private group, a parent without the sticky bit, a sticky
/// 1777 parent. An owner of another account is pinned on stated facts in OwnedDirectoryChainTests.
/// </summary>
public sealed partial class RestoreHomeBindsTests
{
    private const UnixFileMode UserOnlyMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode EveryAccountMode = UserOnlyMode
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private const UnixFileMode GroupWriteMode = UserOnlyMode | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute;

    private const string TrustedRemedy = "another local account could have made it or could replace it, and seed the packages the gate trusts;";

    private static uint Me => UnixIdentity.EffectiveUserId();

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void AnExistingOutsidePackagesRootEveryAccountCanWrite_IsATrustRefusalNamingItsOwnerAndMode()
    {
        RequireLinux();
        string root = Directory.CreateDirectory(Path.Combine(_root, "pk-open"), UserOnlyMode).FullName;
        File.SetUnixFileMode(root, EveryAccountMode);

        TrustFailureException exception = TrustRefused(Request(root));

        AssertTrustRefusal(exception, root, $"{root} (owner {Me}, mode 777) is writable by every account");
    }

    // The root's group is one the user is in but not the user's private group (wheel, docker, ...): its members can write
    // into it, so it is refused; the group-write bit of the private group itself is allowed.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void AnExistingOutsidePackagesRootWritableByAForeignGroup_IsATrustRefusal()
    {
        RequireLinux();
        string root = Directory.CreateDirectory(Path.Combine(_root, "pk-group"), UserOnlyMode).FullName;
        string? group = SupplementaryGroup();
        Assert.SkipWhen(group is null, "the user is in no group besides the primary one, so no foreign group can be set.");
        _ = RunTool("chgrp", group, root);
        File.SetUnixFileMode(root, GroupWriteMode);

        TrustFailureException exception = TrustRefused(Request(root));

        AssertTrustRefusal(exception, root, $"{root} (owner {Me}, mode 770) is writable by its group, and the group is not the gate user's own private group");
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void AnExistingOutsidePackagesRootWritableByThePrivateGroup_IsNotRefused()
    {
        RequireLinux();
        Assert.SkipWhen(TmpEntryOwnership.OwnPrivateGroupId() is null, "the user's primary group is not a private group on this host.");
        string root = Directory.CreateDirectory(Path.Combine(_root, "pk-private"), UserOnlyMode).FullName;
        File.SetUnixFileMode(root, GroupWriteMode);
        using EnvironmentScope scope = new(("HOME", _home), ("XDG_CACHE_HOME", null), ("XDG_RUNTIME_DIR", null));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(root), _runDirectory);

        Assert.Empty(home.WritableHomeRoots ?? []);
    }

    // A parent every account can write without the sticky bit lets another account rename the user's root away and put its
    // own in its place between runs: refused, naming the parent - an existing root and one Prepare has just made alike (the
    // missing root is made first, then refused, so no restore ever reads it).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [UnsupportedOSPlatform("windows")]
    public void AnOutsidePackagesRootUnderAParentEveryAccountCanWriteWithoutTheStickyBit_IsATrustRefusalNamingTheParent(bool exists)
    {
        RequireLinux();
        string parent = Directory.CreateDirectory(Path.Combine(_root, "open-parent"), UserOnlyMode).FullName;
        string root = Path.Combine(parent, "pk");
        if (exists)
        {
            _ = Directory.CreateDirectory(root, UserOnlyMode);
        }

        File.SetUnixFileMode(parent, EveryAccountMode);

        TrustFailureException exception = TrustRefused(Request(root));

        AssertTrustRefusal(
            exception,
            root,
            $"{parent} (owner {Me}, mode 777) is writable by other accounts and has no sticky bit, so they can rename or replace the entries in it");
        Assert.True(Directory.Exists(root), "the refusal of a missing root is the chain check after it was made");
    }

    // The shape of /tmp and /var/tmp: a sticky parent every account can write, holding the user's own 0700 root, existing or
    // just made - no refusal.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [UnsupportedOSPlatform("windows")]
    public void AUserOnlyOutsidePackagesRootUnderAStickyParentEveryAccountCanWrite_IsNotRefused(bool exists)
    {
        RequireLinux();
        string parent = Directory.CreateDirectory(Path.Combine(_root, "sticky-parent"), UserOnlyMode).FullName;
        string root = Path.Combine(parent, "pk");
        if (exists)
        {
            _ = Directory.CreateDirectory(root, UserOnlyMode);
        }

        File.SetUnixFileMode(parent, EveryAccountMode | UnixFileMode.StickyBit);
        using EnvironmentScope scope = new(("HOME", _home), ("XDG_CACHE_HOME", null), ("XDG_RUNTIME_DIR", null));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(root), _runDirectory);

        Assert.Empty(home.WritableHomeRoots ?? []);
        Assert.True(Directory.Exists(root));
    }

    // An existing root whose chain passes but which holds an entry every account can write (seeded while it was open, or an
    // archive extracted with its modes) is refused, naming the first such entry with the owner and mode lstat reads.
    [Theory]
    [InlineData("directory")]
    [InlineData("nested file")]
    [UnsupportedOSPlatform("windows")]
    public void AnExistingOutsidePackagesRootHoldingAnEntryEveryAccountCanWrite_IsATrustRefusalNamingTheEntry(string shape)
    {
        RequireLinux();
        string root = Directory.CreateDirectory(Path.Combine(_root, "pk-seeded"), UserOnlyMode).FullName;
        string package = Directory.CreateDirectory(Path.Combine(root, "newtonsoft.json", "13.0.3"), UserOnlyMode).FullName;
        string entry = package;
        if (shape is "nested file")
        {
            entry = Path.Combine(package, "newtonsoft.json.nuspec");
            File.WriteAllText(entry, "<package />");
        }

        File.SetUnixFileMode(entry, EveryAccountMode);

        TrustFailureException exception = TrustRefused(Request(root));

        AssertTrustRefusal(exception, root, $"{root} holds an entry another account owns or can write to: {entry} (owner {Me}, mode 777)");
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void AnExistingOutsidePackagesRootWhoseEntriesAreTheUsersOwn_IsNotRefused()
    {
        RequireLinux();
        string root = Directory.CreateDirectory(Path.Combine(_root, "pk-clean"), UserOnlyMode).FullName;
        WriteFile(Path.Combine(root, "newtonsoft.json", "13.0.3", "newtonsoft.json.nuspec"), "<package />");
        using EnvironmentScope scope = new(("HOME", _home), ("XDG_CACHE_HOME", null), ("XDG_RUNTIME_DIR", null));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(root), _runDirectory);

        Assert.Empty(home.WritableHomeRoots ?? []);
    }

    // Prepare under the fixture home refuses the request with the trust refusal; the writable home roots of an accepted plan
    // are named in the failure.
    private TrustFailureException TrustRefused(BuildRequest request)
    {
        using EnvironmentScope scope = new(("HOME", _home), ("XDG_CACHE_HOME", null), ("XDG_RUNTIME_DIR", null));

        RestoreHome? plan = null;
        Exception? refusal = Record.Exception(() => plan = RestoreHomeBinds.Prepare(request, _runDirectory));

        if (refusal is null)
        {
            Assert.Fail("not refused; the writable home roots: " + string.Join(", ", plan?.WritableHomeRoots ?? []));
        }

        return Assert.IsType<TrustFailureException>(refusal);
    }

    private static void AssertTrustRefusal(TrustFailureException exception, string root, string reason)
    {
        Assert.StartsWith($"the packages root {root} outside $HOME cannot be trusted: {reason}; {TrustedRemedy}", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith("point NUGET_PACKAGES at a folder under $HOME (#1426)", exception.Message, StringComparison.Ordinal);
    }

    // A group of the user other than the primary one, as `id -G` lists them, or null when there is none.
    private static string? SupplementaryGroup()
    {
        string primary = RunTool("id", "-g").Trim();
        return RunTool("id", "-G").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(gid => !string.Equals(gid, primary, StringComparison.Ordinal));
    }

    private static string RunTool(string tool, params string[] arguments)
    {
        ProcessStartInfo startInfo = new(tool) { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException(tool + " did not start.");
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output;
    }
}
