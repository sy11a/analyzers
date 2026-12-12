using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The scratch tree and the process state the <see cref="SandboxProgramTrust"/> test classes share: a temporary base
/// directory with a planted checkout and a current directory of its own, the process state (PATH, current directory) put
/// back on dispose, and the ownership seam put back to null. The classes whose candidate <c>bwrap</c> is a symlink to a
/// real file in a directory of its own also share where that file lives and how it is written.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class SandboxProgramScratch : IDisposable
{
    // The owner a root-owned path has, and the mode bits of a path nobody may write to.
    internal const uint RootUid = 0;

    internal const uint CleanMode = 0;

    // The owner a user-owned path has: a fixed one keeps a row's message the same on every host.
    internal const uint UserUid = 1000;

    // S_IWGRP (0020 octal).
    internal const uint GroupWrite = 0b0_010_000;

    private readonly ProcessStateScope _state = new();

    internal SandboxProgramScratch(string prefix)
    {
        Base = RealPath.Of(Directory.CreateTempSubdirectory(prefix).FullName);
        _ = PlantedGit.CreateRepository(Base, "checkout");
        _ = Directory.CreateDirectory(Cwd);
        Directory.SetCurrentDirectory(Cwd);
    }

    internal string Base { get; }

    internal string Checkout => Path.Combine(Base, "checkout");

    internal string Cwd => Path.Combine(Base, "cwd");

    internal string Marker => Path.Combine(Base, "hostile-ran");

    // The PATH entry the candidate is found in: a user-owned directory outside the checkout and the current directory.
    internal string PlantBin => Path.Combine(Base, "plant");

    // The directory the candidate's final component really resolves to: a directory of its own, so the real path's chain
    // holds a level the candidate's own name chain does not.
    internal string RealBin => Path.Combine(Base, "real");

    // The candidate the resolution answers: the lexical name the callers start.
    internal string Candidate => Path.Combine(PlantBin, "bwrap");

    // The resolved real file: the end of the candidate's link chain.
    internal string RealFile => Path.Combine(RealBin, "bwrap-real");

    // The two directories and the executable real file that records its start in the marker.
    internal void PlantRealFile()
    {
        _ = Directory.CreateDirectory(PlantBin);
        _ = Directory.CreateDirectory(RealBin);
        File.WriteAllText(RealFile, "#!/bin/sh\n: > '" + Marker + "'\nexit 0\n");
        File.SetUnixFileMode(RealFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // The ownership read runs only where the check reads at all (Linux, x64 or arm64): elsewhere the resolution refuses
    // with the stat limitation before the walk, and no seam answer is ever asked for.
    internal static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the ownership check reads Linux's libc stat");

    // The resolution is refused (no path, a refusal) and the refusal holds every fragment; the refusal is returned for
    // the row's own further checks.
    internal static string RefusedBy(SandboxProgramResolution resolution, params string[] fragments)
    {
        Assert.Null(resolution.Path);
        Assert.NotNull(resolution.Refused);
        string refused = resolution.Refused;
        Assert.All(fragments, fragment => Assert.Contains(fragment, refused, StringComparison.Ordinal));
        return refused;
    }

    public void Dispose()
    {
        // The seam is static: a row that left it set would change every later test's answers.
        SandboxProgramTrust.OwnershipRead = null;
        _state.Dispose();
        PlantedGit.RemoveQuietly(Base);
    }
}
