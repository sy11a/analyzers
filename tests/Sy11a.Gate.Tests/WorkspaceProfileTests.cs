using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

public sealed class WorkspaceProfileTests
{
    private const string GoodId = "Acme.Sy11a.Profile";

    private const string GoodVersion = "1.2.3";

    [Theory]
    [InlineData(GoodId)]
    [InlineData("a")]
    [InlineData("A_b-c.d")]
    [InlineData("Profile2")]
    public void Validate_ANuGetId_IsAccepted(string id) => Assert.Null(WorkspaceProfile.Validate(id, GoodVersion));

    [Fact]
    public void Validate_AnIdOfExactly100Characters_IsAccepted() =>
        Assert.Null(WorkspaceProfile.Validate(new string('a', 100), GoodVersion));

    [Theory]
    [InlineData("a\"b")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a&b")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("..")]
    [InlineData("a..b")]
    [InlineData("../a")]
    [InlineData(".a")]
    [InlineData("a.")]
    [InlineData("-a")]
    [InlineData("a b")]
    [InlineData("a*")]
    [InlineData("a\n")]
    [InlineData("a.b\n")]
    public void Validate_AnIdOutsideTheNuGetGrammar_IsRefused(string id)
    {
        string? error = WorkspaceProfile.Validate(id, GoodVersion);

        Assert.NotNull(error);
        Assert.Contains("profile.id '" + id + "' is not a valid NuGet package id", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_AnEmptyId_IsRefused() =>
        Assert.Equal("gate.json: profile.id must not be empty", WorkspaceProfile.Validate(string.Empty, GoodVersion));

    [Fact]
    public void Validate_AnIdLongerThan100Characters_IsRefused() =>
        Assert.Equal("gate.json: profile.id must be at most 100 characters", WorkspaceProfile.Validate(new string('a', 101), GoodVersion));

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("0.0.0")]
    [InlineData("1.0.0-beta")]
    [InlineData("1.0.0-beta.1")]
    [InlineData("1.0.0-pre-release")]
    [InlineData("1.0.0-Beta.2")]
    [InlineData("1.0.0-Beta")]
    [InlineData("0.1.0")]
    [InlineData("10.20.30")]
    public void Validate_AStrictVersion_IsAccepted(string version) => Assert.Null(WorkspaceProfile.Validate(GoodId, version));

    [Theory]
    [InlineData("[1.2.3]")]
    [InlineData("[1.0,2.0)")]
    [InlineData("(,2.0]")]
    [InlineData(">=1.2.3")]
    [InlineData("1.*")]
    [InlineData("1.2.*")]
    [InlineData("*")]
    [InlineData("v1.2.3")]
    [InlineData("V1.2.3")]
    [InlineData("1.2.3+meta")]
    [InlineData("1.2.3-beta+meta")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3-beta..1")]
    [InlineData(" 1.2.3")]
    [InlineData("1.2.3\"/><x")]
    [InlineData("1.0.0\n")]
    [InlineData("1.0.0-beta\n")]
    [InlineData("01.0.0")]
    [InlineData("1.00.0")]
    [InlineData("1.0.01")]
    public void Validate_AVersionOutsideTheStrictGrammar_IsRefused(string version)
    {
        string? error = WorkspaceProfile.Validate(GoodId, version);

        Assert.NotNull(error);
        Assert.Contains("profile.version '" + version + "' must be MAJOR.MINOR.PATCH", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_AnEmptyVersion_IsRefused() =>
        Assert.Equal("gate.json: profile.version must not be empty", WorkspaceProfile.Validate(GoodId, string.Empty));
}
