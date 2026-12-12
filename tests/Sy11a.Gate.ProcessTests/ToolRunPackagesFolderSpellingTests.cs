using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1413, #1369 S3: the run's packages folder (<see cref="ToolPackages.RunFolder"/>, NUGET_PACKAGES of the restore and the load
/// child) resolves as its own spelling at every plan of both tool sandboxes: a run folder reached through a link - the folder
/// itself, or a directory above it - is refused naming TMPDIR (where <see cref="ToolPackages.ForRun"/> puts it), before the
/// plan creates anything. Both plans pin the run folder (<c>ToolSandboxPlan.PackagesPins</c>), so a folder moved away and
/// replanted at its spelling fails the pin comparison. The subject of the rows before S3 - the gate-owned, persistent
/// <c>$XDG_CACHE_HOME/sy11a-arch/packages</c> and its <c>nuget-scratch</c> - is gone with ToolPackagesFolder; the protection
/// carries over to the run folder.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolRunPackagesFolderSpellingTests : IDisposable
{
    private readonly ToolPlanFixture _fixture = new("sy11a-tool-run-packages-spelling-");

    public void Dispose() => _fixture.Dispose();

    // The link is the run folder itself (<root>/linked -> <root>/elsewhere), or a directory above it (<root>/a/b/run-packages,
    // `a` a link to <root>/elsewhere).
    [Theory]
    [InlineData(ToolPlanFixture.Restore, "self")]
    [InlineData(ToolPlanFixture.Load, "self")]
    [InlineData(ToolPlanFixture.Restore, "above")]
    [InlineData(ToolPlanFixture.Load, "above")]
    public void ARunFolderReachedThroughALink_IsRefused_AndThePlanCreatesNothing(string plan, string linked)
    {
        string elsewhere = _fixture.Folder("elsewhere");
        string spelled;
        string real;
        if (linked is "self")
        {
            spelled = _fixture.Link("linked", elsewhere);
            real = elsewhere;
        }
        else
        {
            real = _fixture.Folder(Path.Combine("elsewhere", "b", "run-packages"));
            _ = _fixture.Link("a", elsewhere);
            spelled = Path.Combine(_fixture.Root, "a", "b", "run-packages");
        }

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => _fixture.Plan(plan, packages: _fixture.Packages with { RunFolder = spelled }));

        string subject = ToolPlanFixture.Subject(plan);
        Assert.Equal(
            $"the run's packages folder {spelled} resolves to {real}, not to its own spelling; {subject} binds it by its spelling, and so does the next sandbox of the tool, and code in an earlier sandbox may have swapped a part of it for a link, so the next use would reach what the link names; point TMPDIR at a folder reached without links (decision 0009, #1404)",
            refusal.Message);
        Assert.False(Directory.Exists(_fixture.HostRoot), "the refused plan created the host packages root");
        Assert.Empty(Directory.EnumerateFileSystemEntries(_fixture.Run));
    }

    // Both plans pin the run folder: moved away and a new one made at its spelling, it fails the pin comparison the sandbox
    // start runs.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ThePlan_PinsTheRunFolder_AndAReplantedFolderFailsThePin(string plan)
    {
        ToolPackages packages = _fixture.Packages;

        BuildSandbox sandbox = _fixture.Plan(plan);

        IReadOnlyList<SandboxRootPin> pins = ToolPlanFixture.PinsOf(sandbox, packages.RunFolder);

        Directory.Move(packages.RunFolder, packages.RunFolder + "-moved");
        _ = Directory.CreateDirectory(packages.RunFolder);

        Assert.Contains(packages.RunFolder, ToolPlanFixture.PinRefusal(pins).Message, StringComparison.Ordinal);
    }
}
