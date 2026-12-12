using System.Reflection;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The PATH fallback of the msbuild resolver trusts only an msbuild.exe under a Program Files root (#467): a Visual Studio layout
/// anywhere else on PATH is refused before its version is asked, and with no Program Files root known the branch fails closed. The
/// probes are fakes and vswhere is never found, so only the PATH branch runs.
/// </summary>
public sealed class MsBuildResolverProgramFilesTests
{
    private const string ProgramFiles = "/pf";

    private const string ProgramFilesX86 = "/pf86";

    private static async Task<(MsBuildResolver.Result Result, List<string> Probed)> LocateAsync(
        string onPath, string? programFiles, string? programFilesX86)
    {
        List<string> probed = [];
        MsBuildResolver.SystemProbe system = new(IsWindows: true, ProgramFilesX86: programFilesX86, PathLookup: _ => onPath)
        {
            ProgramFiles = programFiles,
        };
        // Only the PATH hit exists: vswhere under the x86 root is missing, so the resolver falls through to PATH.
        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(
            system, RecordingProbe(probed), path => string.Equals(path, onPath, StringComparison.Ordinal), TestContext.Current.CancellationToken);
        return (result, probed);
    }

    private static MsBuildResolver.ProcessProbeAsync RecordingProbe(List<string> probed)
    {
        return (file, _, _, _) =>
        {
            probed.Add(file);
            return Task.FromResult(new MsBuildResolver.ProcessProbeOutcome(0, "17.9.0\n", string.Empty));
        };
    }

    private static void AssertProgramFilesRefusal(MsBuildResolver.Result result, List<string> probed, string onPath)
    {
        Assert.Null(result.MsBuildPath);
        Assert.Null(result.MsBuildRoot);
        Assert.NotNull(result.Refusal);
        Assert.Equal("SY-WORKSPACE", result.Refusal.Id);
        Assert.Contains("must be under Program Files", result.Refusal.Message, StringComparison.Ordinal);
        Assert.Contains(onPath, result.Refusal.Message, StringComparison.Ordinal);
        Assert.Empty(probed);
    }

    [Theory]
    [InlineData("/home/me/tools/MSBuild/Current/Bin/MSBuild.exe")]
    [InlineData("/home/me/tools/MSBuild/Current/Bin/amd64/MSBuild.exe")]
    [InlineData("/pf-evil/vs/MSBuild/Current/Bin/MSBuild.exe")]
    [InlineData("/pf86x/vs/MSBuild/Current/Bin/MSBuild.exe")]
    public async Task AVisualStudioLayoutOutsideBothProgramFilesRoots_IsRefusedAndNeverProbedAsync(string onPath)
    {
        (MsBuildResolver.Result result, List<string> probed) = await LocateAsync(onPath, ProgramFiles, ProgramFilesX86);

        AssertProgramFilesRefusal(result, probed, onPath);
    }

    // The PATH hit and the Program Files root share one spelling through a link cycle: a fallback to the spelling would call
    // the hit "under Program Files", but neither can be resolved, so it is refused.
    [Fact]
    public async Task AVisualStudioLayoutWhoseProgramFilesRootIsALinkCycle_IsRefusedAndNeverProbedAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        string temp = Directory.CreateTempSubdirectory("sy11a-pf-cycle-").FullName;
        try
        {
            _ = LinkCycle.In(temp);
            string programFiles = Path.Combine(temp, "a", "pf");
            string onPath = programFiles + "/vs/MSBuild/Current/Bin/MSBuild.exe";

            (MsBuildResolver.Result result, List<string> probed) = await LocateAsync(onPath, programFiles, programFilesX86: null);

            AssertProgramFilesRefusal(result, probed, onPath);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task WithNoProgramFilesRootKnown_ThePathBranchFailsClosedAsync()
    {
        const string onPath = "/pf/vs/MSBuild/Current/Bin/MSBuild.exe";

        (MsBuildResolver.Result result, List<string> probed) = await LocateAsync(onPath, programFiles: null, programFilesX86: null);

        AssertProgramFilesRefusal(result, probed, onPath);
    }

    [Theory]
    [InlineData("/pf/vs/MSBuild/Current/Bin/MSBuild.exe", ProgramFiles, null)]
    [InlineData("/pf86/vs/MSBuild/Current/Bin/MSBuild.exe", null, ProgramFilesX86)]
    [InlineData("/pf/vs/MSBuild/Current/Bin/arm64/MSBuild.exe", ProgramFiles, ProgramFilesX86)]
    [InlineData("/pf86/vs/MSBuild/Current/Bin/amd64/MSBuild.exe", ProgramFiles, ProgramFilesX86)]
    public async Task AVisualStudioLayoutUnderEitherProgramFilesRoot_IsAcceptedAndItsResolvedExeProbedAsync(
        string onPath, string? programFiles, string? programFilesX86)
    {
        (MsBuildResolver.Result result, List<string> probed) = await LocateAsync(onPath, programFiles, programFilesX86);

        Assert.Null(result.Refusal);
        string root = onPath[..onPath.IndexOf("/Bin/", StringComparison.Ordinal)];
        string resolvedRoot = ResolvedPath.Of(root);
        string resolvedExe = Path.Combine(resolvedRoot, Path.GetRelativePath(root, onPath));
        Assert.Equal(resolvedRoot, result.MsBuildRoot);
        Assert.Equal(resolvedExe, result.MsBuildPath);
        Assert.Equal([resolvedExe], probed);
    }

    [Fact]
    public async Task AStrayLayoutOutsideProgramFiles_IsRefusedForItsLayoutFirstAsync()
    {
        const string onPath = "/home/me/tools/msbuild.exe";

        (MsBuildResolver.Result result, List<string> probed) = await LocateAsync(onPath, ProgramFiles, ProgramFilesX86);

        Assert.NotNull(result.Refusal);
        Assert.Contains("not in a layout the resolver recognises", result.Refusal.Message, StringComparison.Ordinal);
        Assert.Empty(probed);
    }

    // The default probe reads the two roots from SpecialFolder (operating-system evaluated), never from the ProgramFiles
    // environment variables PATH shares a process environment with; an empty folder (any non-Windows host) becomes null.
    [Fact]
    public void TheDefaultSystemProbe_TakesTheProgramFilesRootsFromSpecialFolder()
    {
        MethodInfo method = typeof(MsBuildResolver).GetMethod("DefaultSystemProbe", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(method);

        MsBuildResolver.SystemProbe probe = (MsBuildResolver.SystemProbe)method.Invoke(obj: null, parameters: null)!;

        Assert.Equal(OperatingSystem.IsWindows(), probe.IsWindows);
        Assert.Equal(NullIfEmpty(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)), probe.ProgramFiles);
        Assert.Equal(NullIfEmpty(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)), probe.ProgramFilesX86);
    }

    private static string? NullIfEmpty(string value) => value.Length is 0 ? null : value;
}
