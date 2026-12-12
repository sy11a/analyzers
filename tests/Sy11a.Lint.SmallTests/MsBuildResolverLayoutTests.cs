using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The Visual Studio layout check of the msbuild resolver is pure path logic: only <c>...\MSBuild\Current\Bin[\amd64|\arm64]\MSBuild.exe</c>
/// is accepted, and the root handed to the compiler pin is the <c>Current</c> folder. The paths use forward slashes, which every host reads.
/// </summary>
public sealed class MsBuildResolverLayoutTests
{
    private static string Slashes(string? path) => (path ?? string.Empty).Replace('\\', '/');

    [Theory]
    [InlineData("/vs/MSBuild/Current/Bin/MSBuild.exe")]
    [InlineData("/vs/MSBuild/Current/Bin/amd64/MSBuild.exe")]
    [InlineData("/vs/MSBuild/Current/Bin/arm64/MSBuild.exe")]
    public void TheThreeVisualStudioLayouts_GiveTheCurrentFolderAsTheRoot(string msBuildPath)
    {
        MsBuildResolver.Result result = MsBuildResolver.ComputeResultOrRefusal(msBuildPath);

        Assert.Null(result.Refusal);
        Assert.Equal(msBuildPath, result.MsBuildPath);
        Assert.Equal("/vs/MSBuild/Current", Slashes(result.MsBuildRoot));
    }

    [Theory]
    [InlineData("/vs/msbuild/current/bin/MSBUILD.EXE")]
    [InlineData("/vs/MSBUILD/CURRENT/BIN/AMD64/msbuild.exe")]
    [InlineData("/vs/MSBuild/Current/BIN/ARM64/msbuild.exe")]
    public void DirectoryNames_AreComparedWithoutCase(string msBuildPath)
    {
        MsBuildResolver.Result result = MsBuildResolver.ComputeResultOrRefusal(msBuildPath);

        Assert.Null(result.Refusal);
        Assert.NotNull(result.MsBuildRoot);
        Assert.EndsWith("/current", Slashes(result.MsBuildRoot), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheInstallationAboveMSBuild_MayBeShallowButTheMSBuildFolderMustBeNamedMSBuild()
    {
        MsBuildResolver.Result result = MsBuildResolver.ComputeResultOrRefusal("/MSBuild/Current/Bin/MSBuild.exe");

        Assert.Null(result.Refusal);
        Assert.Equal("/MSBuild/Current", Slashes(result.MsBuildRoot));
    }

    [Theory]
    [InlineData("/tools/msbuild.exe")]
    [InlineData("/vs/MSBuild/Current/Bin/x86/MSBuild.exe")]
    [InlineData("/vs/MSBuild/Current/amd64/MSBuild.exe")]
    [InlineData("/vs/MSBuild/Current/MSBuild.exe")]
    [InlineData("/vs/MSBuild/17.0/Bin/MSBuild.exe")]
    [InlineData("/vs/Other/Current/Bin/MSBuild.exe")]
    [InlineData("/vs/MSBuild/Current/Bin/amd64/extra/MSBuild.exe")]
    [InlineData("/MSBuild.exe")]
    [InlineData("/Bin/MSBuild.exe")]
    [InlineData("/Current/Bin/MSBuild.exe")]
    [InlineData("MSBuild.exe")]
    [InlineData("")]
    public void AnyOtherLayout_IsRefusedWithAWorkspaceProblemAndNoRoot(string msBuildPath)
    {
        MsBuildResolver.Result result = MsBuildResolver.ComputeResultOrRefusal(msBuildPath);

        Assert.Null(result.MsBuildPath);
        Assert.Null(result.MsBuildRoot);
        Assert.NotNull(result.Refusal);
        Assert.Equal("SY-WORKSPACE", result.Refusal.Id);
        Assert.Contains("not in a layout the resolver recognises", result.Refusal.Message, StringComparison.Ordinal);
        Assert.Contains($"'{msBuildPath}'", result.Refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AmdAndArmFolders_NeedTheBinFolderAboveThem()
    {
        MsBuildResolver.Result noBin = MsBuildResolver.ComputeResultOrRefusal("/vs/MSBuild/Current/arm64/MSBuild.exe");
        MsBuildResolver.Result withBin = MsBuildResolver.ComputeResultOrRefusal("/vs/MSBuild/Current/Bin/arm64/MSBuild.exe");

        Assert.NotNull(noBin.Refusal);
        Assert.Null(withBin.Refusal);
    }
}
