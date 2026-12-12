namespace Sy11a.Gate.BuildLogger.Tests;

// #1473 (PR #1484 review minor 4): the host's closed mounts in the logger's Parameters (BuildLoggerClosedMounts) - one
// `;closedMount=<base64 path>` part per mount beyond /tmp and /run, read back by TryRead - and the parser's filter against a
// given mount list. This file uses the API the minors added, so it does not compile on their base (5fa3cf96b).
public sealed class BuildLoggerClosedMountsTests
{
    private const string Bubblewrap = "/usr/bin/bwrap";

    // The mounts the Parameters string of `sandbox` carries, read back part by part.
    private static List<string> ReadBack(BuildSandbox sandbox)
    {
        string parameters = BuildLoggerClosedMounts.Parameters(sandbox);
        List<string> mounts = [];
        foreach (string part in parameters.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.True(BuildLoggerClosedMounts.TryRead(part, out string? mount), "a part of Parameters is no closedMount part: " + part);
            mounts.Add(Assert.IsType<string>(mount));
        }

        return mounts;
    }

    // A home with its closed folders and closed roots - one with a `;` and a `=` in its name - round-trip in ClosedMounts'
    // order, then the roots, without /tmp and /run and without a duplicate.
    [Fact]
    public void Parameters_RoundTripThroughTryRead_IncludingAPathWithASemicolon()
    {
        using TempDirectory temp = new();
        string home = temp.Combine("home");
        _ = Directory.CreateDirectory(Path.Combine(home, ".cache"));
        string odd = temp.Combine("closed;a=b");
        BuildSandbox sandbox = new([], [], Bubblewrap, new RestoreHome(home, []), ClosedRoots: [odd, "/tmp", Path.Combine(home, ".cache")]);

        List<string> mounts = ReadBack(sandbox);

        List<string> expected = [.. BuildSandboxArguments.ClosedMounts(home).Except(BuildSandboxArguments.TmpfsMounts, StringComparer.Ordinal), odd];
        Assert.Equal(expected, mounts, StringComparer.Ordinal);
        Assert.Contains(Path.Combine(home, ".cache"), mounts, StringComparer.Ordinal);
    }

    // The probe's sandbox (no home, no closed root) closes nothing beyond /tmp and /run: no part at all.
    [Fact]
    public void Parameters_OfASandboxThatClosesOnlyTmpAndRun_IsEmpty()
        => Assert.Empty(BuildLoggerClosedMounts.Parameters(new BuildSandbox([], [], Bubblewrap)));

    [Theory]
    [InlineData("skippedImports", false, null)]
    [InlineData("closedMount", false, null)]
    [InlineData("closedMount=!!!", true, null)]
    [InlineData("closedMount=cmVsYXRpdmUvcGF0aA==", true, null)]
    [InlineData("closedMount=L3gvY2xvc2Vk", true, "/x/closed")]
    public void TryRead_ClaimsOnlyClosedMountPartsAndYieldsOnlyAbsolutePaths(string part, bool claimed, string? expected)
    {
        Assert.Equal(claimed, BuildLoggerClosedMounts.TryRead(part, out string? mount));
        Assert.Equal(expected, mount);
    }

    // The parser's filter against a given list keeps what lies at or under one of its mounts, nothing else.
    [Fact]
    public void UnderTmpfs_AgainstGivenMounts_KeepsOnlyPathsUnderThem()
    {
        IReadOnlyList<string> kept = SkippedImportParser.UnderTmpfs(["/x/closed/a.props", "/x/closedx/a.props", "/tmp/a.props", "/x/closed"], ["/x/closed"]);

        Assert.Equal(["/x/closed/a.props", "/x/closed"], kept, StringComparer.Ordinal);
    }
}
