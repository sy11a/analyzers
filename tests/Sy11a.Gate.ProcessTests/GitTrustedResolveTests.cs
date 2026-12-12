using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// <see cref="GitExecutable.ResolveTrusted"/> (#1042): git, which every gate step starts by a resolved full path, passes
/// the same ownership check docker, tar and bwrap pass. A git planted in a user-owned directory of a trusted PATH entry
/// (<c>~/.local/bin</c>) is refused with the refusal text of the check - the plant's path, the violated condition and the
/// noun "git executable" - and is never started; the same plant answered as root-owned through the seam is accepted and
/// IS started, so the refusal comes from the ownership check and from nothing else about the fixture. The start site
/// <see cref="GitRepositoryRoot.ShowToplevel"/> stands for every site that resolves git. The PATH and the current
/// directory are process wide and are put back. Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class GitTrustedResolveTests : IDisposable
{
    private readonly SandboxProgramScratch _scratch = new("sy11a-git-trust-");

    public void Dispose() => _scratch.Dispose();

    // The fake git that leaves the marker when anything starts it (a shell builtin: the PATH holds nothing else), alone on
    // the PATH in a user-owned directory.
    private string PlantGitOnThePath()
    {
        string git = PlantedGit.Plant(_scratch.PlantBin, "#!/bin/sh\n: > '" + _scratch.Marker + "'\nexit 0\n");
        ProcessStateScope.SetPath(_scratch.PlantBin);
        return git;
    }

    [Fact]
    public void ResolveTrusted_WithAUserOwnedGitOnATrustedPathEntry_IsRefusedWithTheCheckTextAndStartsNothing()
    {
        SandboxProgramScratch.RequireLinux();
        _ = PlantGitOnThePath();

        SandboxProgramResolution resolution = GitExecutable.ResolveTrusted(_scratch.Checkout);

        _ = SandboxProgramScratch.RefusedBy(resolution, _scratch.PlantBin, "not root (uid 0)", "git executable");
        Assert.False(File.Exists(_scratch.Marker), "the resolution started the planted git");
    }

    [Fact]
    public void ResolveTrusted_WithTheSamePlantAnsweredAsRootOwned_AnswersItsPath()
    {
        SandboxProgramScratch.RequireLinux();
        string git = PlantGitOnThePath();
        RootOwnedSeam.Set();

        SandboxProgramResolution resolution = GitExecutable.ResolveTrusted(_scratch.Checkout);

        Assert.Equal(git, resolution.Path, StringComparer.Ordinal);
        Assert.Null(resolution.Refused);
    }

    [Fact]
    public void ResolveTrusted_WithNoGitOnTheTrustedPath_IsNotARefusal()
    {
        SandboxProgramScratch.RequireLinux();
        ProcessStateScope.SetPath(PlantedGit.CreateEmptyBin(_scratch.Base));

        SandboxProgramResolution resolution = GitExecutable.ResolveTrusted(_scratch.Checkout);

        Assert.Null(resolution.Path);
        Assert.Null(resolution.Refused);
    }

    [Fact]
    public void AStartSite_WithAUserOwnedGitOnATrustedPathEntry_StartsNoGit()
    {
        SandboxProgramScratch.RequireLinux();
        _ = PlantGitOnThePath();

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(_scratch.Checkout);

        Assert.Null(probe.Root);
        Assert.NotNull(probe.Refusal);
        Assert.False(File.Exists(_scratch.Marker), "the start site ran the planted git");
    }

    [Fact]
    public void AStartSite_WithTheSamePlantAnsweredAsRootOwned_StartsIt()
    {
        SandboxProgramScratch.RequireLinux();
        _ = PlantGitOnThePath();
        RootOwnedSeam.Set();

        _ = GitRepositoryRoot.ShowToplevel(_scratch.Checkout);

        Assert.True(File.Exists(_scratch.Marker), "the root-owned git was not started");
    }
}
