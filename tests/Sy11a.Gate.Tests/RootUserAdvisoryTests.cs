namespace Sy11a.Gate.Tests;

/// <summary>
/// The uid-0 advisory (#995 item 3, decision 0009's accepted limit): the Gate owns the detection, the notice and the shape
/// of the line the lint and the test tool print. The notice is a NOTICE: the line is the whole of it, so these rows pin the
/// words, the uid that earns them, and the line's exact shape on the writer the tool passes. A test host does not run as
/// root, so the uid-0 branch is driven through the pure <c>MessageFor</c>, and the line of THIS run is compared with what
/// the run's own uid earns — the rows hold on a root host (the line is there) and on every other (nothing is written).
/// </summary>
public sealed class RootUserAdvisoryTests
{
    // Only uid 0 earns the notice, and the notice says what the run cannot protect and names the decision that accepted it.
    [Fact]
    public void MessageFor_Uid0_IsTheNoticeOfTheAcceptedLimit()
    {
        string? notice = RootUserAdvisory.MessageFor(0);

        Assert.NotNull(notice);
        Assert.All(
            ["runs as root (effective uid 0)", "cannot protect this run", "decision 0009"],
            words => Assert.Contains(words, notice, StringComparison.Ordinal));
        Assert.DoesNotContain('\n', notice);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(1000u)]
    [InlineData(65534u)]
    [InlineData(uint.MaxValue)]
    public void MessageFor_AnyOtherUid_IsNoNotice(uint uid) => Assert.Null(RootUserAdvisory.MessageFor(uid));

    // The advisory of THIS run is the notice exactly when the process is privileged on Linux (the sandbox is Linux only),
    // and nothing otherwise.
    [Fact]
    public void CurrentMessage_FollowsTheEffectiveUserOfTheProcess()
    {
        string? expected = OperatingSystem.IsLinux() && Environment.IsPrivilegedProcess ? RootUserAdvisory.MessageFor(0) : null;

        Assert.Equal(expected, RootUserAdvisory.CurrentMessage(), StringComparer.Ordinal);
    }

    // The line a tool prints: "{tool}: advisory: {notice}" — one line, the tool's own name in front — and NOTHING (null) on a
    // run that is not root's. The expected line is what the run's own uid earns.
    [Theory]
    [InlineData("sy11a-lint")]
    [InlineData("sy11a-test")]
    public void CurrentLine_IsTheToolsLineOrNullWhenTheRunIsNotRoots(string tool)
    {
        string? expected = RootUserAdvisory.CurrentMessage() is { } notice
            ? $"{tool}: advisory: {notice}"
            : null;

        Assert.Equal(expected, RootUserAdvisory.CurrentLine(tool), StringComparer.Ordinal);
    }

    [Fact]
    public void CurrentLine_RefusesAnUnnamedTool()
    {
        _ = Assert.Throws<ArgumentNullException>(() => RootUserAdvisory.CurrentLine(null!));
        _ = Assert.Throws<ArgumentException>(() => RootUserAdvisory.CurrentLine(" "));
    }
}
