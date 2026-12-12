using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The trust input profile mode builds before the build (0006 R-023): issue #478 adds whether the copy the compiler
/// received must carry a compile-time hash, which only the live dotnet build's logger writes.
/// </summary>
public sealed class InjectTrustPolicyTests
{
    private static BuildRequest Request(BuildTool buildTool)
    {
        string root = Path.Combine(Path.GetTempPath(), "sy11a-inject-trust-unused");
        return new BuildRequest(
            Target: Path.Combine(root, "App.csproj"),
            TempRoot: root,
            TargetsPath: Path.Combine(root, "lint.targets"),
            RepositoryRoot: root,
            Workspace: null,
            RunInfoTemplate: new CheckRunInfo("full", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null),
            SelectedProjects: null,
            SelfPolicy: false,
            BuildWorkingDirectory: root,
            DotnetPath: "dotnet",
            Trust: new TrustRoots(string.Empty, string.Empty, sdkVersion: null),
            TrackedFiles: TrackedFiles.FromGitOutput(string.Empty, root),
            ExpectedProjectsForFull: null,
            Policy: new PolicyResolution([], []),
            InjectGlobalConfigPath: Path.Combine(root, "sy11a.inject.globalconfig"),
            InjectGlobalConfigHash: "0",
            BuildTool: buildTool);
    }

    [Fact]
    public void DotnetMode_RequiresCompileTimeHashes()
    {
        InjectPolicy? inject = InjectTrustPolicy.Build(Request(BuildTool.Dotnet));

        Assert.NotNull(inject);
        Assert.True(inject.RequireCompileTimeHashes);
    }

    [Fact]
    public void MsBuildMode_DoesNotRequireCompileTimeHashes()
    {
        InjectPolicy? inject = InjectTrustPolicy.Build(Request(BuildTool.MsBuild));

        Assert.NotNull(inject);
        Assert.False(inject.RequireCompileTimeHashes);
    }

    [Fact]
    public void TheBannedSymbolsCopyIsStillRecorded_NextToTheFlag()
    {
        InjectPolicy? inject = InjectTrustPolicy.Build(Request(BuildTool.Dotnet) with
        {
            InjectBannedSymbolsCopyPath = "/run/house-rules/BannedSymbols.txt",
            InjectBannedSymbolsCopyHash = "abc",
        });

        Assert.NotNull(inject);
        Assert.True(inject.RequireCompileTimeHashes);
        Assert.Equal("/run/house-rules/BannedSymbols.txt", inject.BannedSymbolsCopyPath);
        Assert.Equal("abc", inject.BannedSymbolsCopyHash);
    }
}
