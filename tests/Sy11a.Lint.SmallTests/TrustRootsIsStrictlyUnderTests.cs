using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1221: <see cref="TrustRoots.IsStrictlyUnder(string, string)"/> is true only below the root, never for the root itself, and
/// <see cref="InjectPackages.RefuseForeignPackageDir"/> names a refused directory and root through the report neutralisation.
/// </summary>
public sealed class TrustRootsIsStrictlyUnderTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-strictlyunder-").FullName;

    public void Dispose() => Directory.Delete(_base, recursive: true);

    [Theory]
    [InlineData("/a/b", "/a", true)]
    [InlineData("/a/b", "/a/", true)]
    [InlineData("/a/b/c", "/a", true)]
    [InlineData("/x", "/", true)]
    [InlineData("/a", "/a", false)]
    [InlineData("/a/", "/a", false)]
    [InlineData("/a", "/a/", false)]
    [InlineData("/", "/", false)]
    [InlineData("/ab", "/a", false)]
    [InlineData("/b", "/a", false)]
    [InlineData("/a/b", "", false)]
    public void IsStrictlyUnder_IsTrueOnlyBelowTheRoot(string resolved, string root, bool expected)
        => Assert.Equal(expected, TrustRoots.IsStrictlyUnder(resolved, root));

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void RefuseForeignPackageDir_NamesADirectoryWithALineBreakAndABacktickNeutralised()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break in a name and a link need Unix");
        string root = Directory.CreateDirectory(Path.Combine(_base, "packages")).FullName;
        string foreign = Directory.CreateDirectory(Path.Combine(_base, "evil\n`dir")).FullName;
        List<ToolProblem> problems = [];

        bool accepted = InjectPackages.RefuseForeignPackageDir(new PolicyPackage("id", "1.0.0"), root, foreign, problems);

        Assert.False(accepted);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Equal(
            $"id 1.0.0: package directory {PathHelper.ResolveFinal(_base)}/evil\\u000A\\u0060dir is not under the trust packages root {PathHelper.ResolveFinal(root)}",
            problem.Message);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void RefuseForeignPackageDir_NamesARootWithALineBreakNeutralised()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break in a name and a link need Unix");
        string root = Directory.CreateDirectory(Path.Combine(_base, "pack\nages")).FullName;
        string foreign = Directory.CreateDirectory(Path.Combine(_base, "elsewhere", "id", "1.0.0")).FullName;
        List<ToolProblem> problems = [];

        Assert.False(InjectPackages.RefuseForeignPackageDir(new PolicyPackage("id", "1.0.0"), root, foreign, problems));

        string message = Assert.Single(problems).Message;
        Assert.DoesNotContain('\n', message);
        Assert.EndsWith($"is not under the trust packages root {PathHelper.ResolveFinal(_base)}/pack\\u000Aages", message, StringComparison.Ordinal);
    }

    // The root spelled with a trailing separator is still the root: refused, like the root itself.
    [Fact]
    public void RefuseForeignPackageDir_TheRootWithATrailingSeparator_IsRefused()
    {
        string root = Directory.CreateDirectory(Path.Combine(_base, "packages")).FullName;
        List<ToolProblem> problems = [];

        Assert.False(InjectPackages.RefuseForeignPackageDir(new PolicyPackage("id", "1.0.0"), root, root + "/", problems));
        Assert.Equal("SY-TRUST", Assert.Single(problems).Id);
    }

    // A package directory that is a link to the root resolves to the root and is refused.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void RefuseForeignPackageDir_ALinkToTheRoot_IsRefused()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break in a name and a link need Unix");
        string root = Directory.CreateDirectory(Path.Combine(_base, "packages")).FullName;
        string versions = Directory.CreateDirectory(Path.Combine(root, "id")).FullName;
        string link = Path.Combine(versions, "1.0.0");
        _ = Directory.CreateSymbolicLink(link, root);
        List<ToolProblem> problems = [];

        Assert.False(InjectPackages.RefuseForeignPackageDir(new PolicyPackage("id", "1.0.0"), root, link, problems));
        Assert.Equal("SY-TRUST", Assert.Single(problems).Id);
    }
}
