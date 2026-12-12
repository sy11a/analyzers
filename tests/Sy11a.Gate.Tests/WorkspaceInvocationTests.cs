using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

public sealed class WorkspaceInvocationTests
{
    private const string TargetMessage = "--changed cannot be combined with a target; the target comes from gate.json";

    [Fact]
    public void Validate_BaseRuleComesFirstEvenWhenOtherRulesFire()
    {
        string? message = WorkspaceInvocation.Validate(
            changed: false, census: false, workspace: "ws", full: true, affected: false, baseRef: "main", output: "o", selfPolicy: true, target: "t");

        Assert.Equal("--base needs --affected or --changed", message);
    }

    [Fact]
    public void Validate_BaseWithChangedAndWorkspace_IsNull()
    {
        Assert.Null(WorkspaceInvocation.Validate(
            changed: true, census: false, workspace: "ws", full: false, affected: false, baseRef: "main", output: null, selfPolicy: false, target: null));
    }

    [Fact]
    public void Validate_BaseWithAffected_IsNull()
    {
        Assert.Null(WorkspaceInvocation.Validate(
            changed: false, census: false, workspace: null, full: false, affected: true, baseRef: "main", output: null, selfPolicy: false, target: null));
    }

    [Fact]
    public void Validate_SelfPolicyFalse_NeverFiresTheSelfPolicyMessage()
    {
        string? message = WorkspaceInvocation.Validate(
            changed: true, census: false, workspace: "ws", full: false, affected: false, baseRef: null, output: null, selfPolicy: false, target: "t");

        Assert.Equal(TargetMessage, message);
    }

    [Fact]
    public void Validate_EmptyBase_StillCountsAsGivenWithoutAffectedOrChanged()
    {
        string? message = WorkspaceInvocation.Validate(
            changed: false, census: false, workspace: null, full: false, affected: false, baseRef: string.Empty, output: null, selfPolicy: false, target: null);

        Assert.Equal("--base needs --affected or --changed", message);
    }

    [Fact]
    public void Validate_BaseWithAffectedAndChanged_PassesTheBaseRule()
    {
        string? message = WorkspaceInvocation.Validate(
            changed: true, census: false, workspace: "ws", full: false, affected: true, baseRef: "main", output: null, selfPolicy: false, target: null);

        Assert.Equal("--changed cannot be combined with --affected", message);
    }

    [Fact]
    public void Validate_PlainGateOptionsWithoutChanged_AreNull()
    {
        Assert.Null(WorkspaceInvocation.Validate(
            changed: false, census: false, workspace: null, full: true, affected: true, baseRef: null, output: "o", selfPolicy: true, target: "t"));
    }

    [Fact]
    public void Validate_NothingGiven_IsNull()
    {
        Assert.Null(WorkspaceInvocation.Validate(
            changed: false, census: false, workspace: null, full: false, affected: false, baseRef: null, output: null, selfPolicy: false, target: null));
    }

    [Fact]
    public void Validate_EmptyWorkspaceWithoutChanged_IsNull()
    {
        Assert.Null(WorkspaceInvocation.Validate(
            changed: false, census: false, workspace: string.Empty, full: false, affected: false, baseRef: null, output: null, selfPolicy: false, target: null));
    }

    [Fact]
    public void Validate_ChangedWithEmptyWorkspace_NeedsWorkspace()
    {
        string? message = WorkspaceInvocation.Validate(
            changed: true, census: false, workspace: string.Empty, full: false, affected: false, baseRef: null, output: null, selfPolicy: false, target: null);

        Assert.Equal("--changed needs --workspace", message);
    }

    [Fact]
    public void Validate_EmptyOutputAndTarget_CountAsGiven()
    {
        Assert.Equal(
            "--changed cannot be combined with --output",
            WorkspaceInvocation.Validate(
                changed: true, census: false, workspace: "ws", full: false, affected: false, baseRef: null, output: string.Empty, selfPolicy: false, target: null));
        Assert.Equal(
            TargetMessage,
            WorkspaceInvocation.Validate(
                changed: true, census: false, workspace: "ws", full: false, affected: false, baseRef: null, output: null, selfPolicy: false, target: string.Empty));
    }

    [Theory]
    [InlineData(true, null, false, false, null, false, null, "--changed needs --workspace")]
    [InlineData(false, "ws", false, false, null, false, null, "--workspace needs --changed or --census")]
    [InlineData(true, "ws", true, true, "o", true, "t", "--changed cannot be combined with --full")]
    [InlineData(true, "ws", true, false, null, false, null, "--changed cannot be combined with --full")]
    [InlineData(true, "ws", false, true, "o", true, "t", "--changed cannot be combined with --affected")]
    [InlineData(true, "ws", false, false, "o", true, "t", "--changed cannot be combined with --output")]
    [InlineData(true, "ws", false, false, null, true, "t", "--changed cannot be combined with --self-policy")]
    [InlineData(true, "ws", false, false, null, true, null, "--changed cannot be combined with --self-policy")]
    [InlineData(true, "ws", false, false, null, false, "t", TargetMessage)]
    [InlineData(true, "ws", false, false, null, false, null, null)]
    [InlineData(false, null, true, false, null, true, "t", null)]
    public void Validate_FollowsTheRuleOrder(bool changed, string? workspace, bool full, bool affected, string? output, bool selfPolicy, string? target, string? expected)
        => Assert.Equal(expected, WorkspaceInvocation.Validate(changed, census: false, workspace, full, affected, baseRef: null, output, selfPolicy, target));

    private const string CensusTargetMessage = "--census cannot be combined with a target; the target comes from gate.json";

    [Fact]
    public void Validate_CensusWithoutWorkspace_NeedsWorkspace()
    {
        Assert.Equal(
            "--census needs --workspace",
            WorkspaceInvocation.Validate(
                changed: false, census: true, workspace: null, full: false, affected: false, baseRef: null, output: null, selfPolicy: false, target: null));
    }

    [Fact]
    public void Validate_CensusWithEmptyWorkspace_NeedsWorkspace()
    {
        Assert.Equal(
            "--census needs --workspace",
            WorkspaceInvocation.Validate(
                changed: false, census: true, workspace: string.Empty, full: false, affected: false, baseRef: null, output: null, selfPolicy: false, target: null));
    }

    [Fact]
    public void Validate_CensusWithChanged_IsRefused()
    {
        Assert.Equal(
            "--census cannot be combined with --changed",
            WorkspaceInvocation.Validate(
                changed: true, census: true, workspace: "ws", full: false, affected: false, baseRef: null, output: null, selfPolicy: false, target: null));
    }

    [Fact]
    public void Validate_CensusWithWorkspaceAlone_IsNull()
    {
        Assert.Null(WorkspaceInvocation.Validate(
            changed: false, census: true, workspace: "ws", full: false, affected: false, baseRef: null, output: null, selfPolicy: false, target: null));
    }

    [Fact]
    public void Validate_BaseWithCensusOnly_StillNeedsAffectedOrChanged()
    {
        Assert.Equal(
            "--base needs --affected or --changed",
            WorkspaceInvocation.Validate(
                changed: false, census: true, workspace: "ws", full: false, affected: false, baseRef: "main", output: null, selfPolicy: false, target: null));
    }

    [Theory]
    [InlineData(true, false, null, false, null, "--census cannot be combined with --full")]
    [InlineData(false, true, null, false, null, "--census cannot be combined with --affected")]
    [InlineData(false, false, "o", false, null, "--census cannot be combined with --output")]
    [InlineData(false, false, "", false, null, "--census cannot be combined with --output")]
    [InlineData(false, false, null, true, null, "--census cannot be combined with --self-policy")]
    [InlineData(false, false, null, false, "t", CensusTargetMessage)]
    [InlineData(false, false, null, false, "", CensusTargetMessage)]
    [InlineData(true, true, "o", true, "t", "--census cannot be combined with --full")]
    [InlineData(false, true, "o", true, "t", "--census cannot be combined with --affected")]
    [InlineData(false, false, "o", true, "t", "--census cannot be combined with --output")]
    [InlineData(false, false, null, true, "t", "--census cannot be combined with --self-policy")]
    public void Validate_CensusWithPlainGateOptions_IsRefusedInRuleOrder(bool full, bool affected, string? output, bool selfPolicy, string? target, string expected)
        => Assert.Equal(expected, WorkspaceInvocation.Validate(changed: false, census: true, workspace: "ws", full, affected, baseRef: null, output, selfPolicy, target));

    [Fact]
    public void Validate_WorkspaceAlone_NeedsChangedOrCensus()
    {
        Assert.Equal(
            "--workspace needs --changed or --census",
            WorkspaceInvocation.Validate(
                changed: false, census: false, workspace: "ws", full: false, affected: false, baseRef: null, output: null, selfPolicy: false, target: null));
    }

    [Fact]
    public void ValidateChangedOnly_WorkspaceAlone_NeedsChangedAndNamesNoCensus()
    {
        Assert.Equal(
            "--workspace needs --changed",
            WorkspaceInvocation.ValidateChangedOnly(
                changed: false, workspace: "ws", full: false, affected: false, baseRef: null, output: null, target: null));
    }

    [Theory]
    [InlineData(false, null, false, false, "main", null, null, "--base needs --affected or --changed")]
    [InlineData(false, "ws", false, false, "main", null, null, "--base needs --affected or --changed")]
    [InlineData(true, null, false, false, null, null, null, "--changed needs --workspace")]
    [InlineData(true, "", false, false, null, null, null, "--changed needs --workspace")]
    [InlineData(true, "ws", true, true, "main", "o", "t", "--changed cannot be combined with --full")]
    [InlineData(true, "ws", false, true, null, "o", "t", "--changed cannot be combined with --affected")]
    [InlineData(true, "ws", false, false, null, "", "t", "--changed cannot be combined with --output")]
    [InlineData(true, "ws", false, false, null, null, "t", TargetMessage)]
    [InlineData(true, "ws", false, false, "main", null, null, null)]
    [InlineData(false, null, true, true, null, "o", "t", null)]
    [InlineData(false, "", false, false, null, null, null, null)]
    public void ValidateChangedOnly_FollowsValidatesRuleOrder(
        bool changed, string? workspace, bool full, bool affected, string? baseRef, string? output, string? target, string? expected)
        => Assert.Equal(expected, WorkspaceInvocation.ValidateChangedOnly(changed, workspace, full, affected, baseRef, output, target));
}
