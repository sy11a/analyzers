using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1340: the signed nuspec's version is compared with the folder's version in NuGet's normal form
/// (<see cref="SignedNuspecIdentity.NormalizeVersion"/>): build metadata dropped, each release part parsed as an integer
/// (leading zeros stripped), padded to three parts, a fourth part of 0 dropped, lower-cased; a release part that is not a
/// non-negative integer gives null, so the versions never match (fail closed).
/// </summary>
public sealed class SignedNuspecIdentityNormalizeVersionTests
{
    [Theory]
    [InlineData("1.0", "1.0.0")]
    [InlineData("1.0.0.0", "1.0.0")]
    [InlineData("1.2.3+sha", "1.2.3")]
    [InlineData("1.2.3-Preview", "1.2.3-preview")]
    [InlineData("01.2.3", "1.2.3")]
    [InlineData("1.01.0", "1.1.0")]
    [InlineData("0.0.0", "0.0.0")]
    public void NormalizeVersion_IsTheFolderSpellingOfTheVersion(string version, string expected)
        => Assert.Equal(expected, SignedNuspecIdentity.NormalizeVersion(version));

    [Theory]
    [InlineData("1.a.0")]
    [InlineData("1..0")]
    [InlineData("-1.0.0")]
    public void NormalizeVersion_OfAReleasePartThatIsNotANonNegativeInteger_IsNull(string version)
        => Assert.Null(SignedNuspecIdentity.NormalizeVersion(version));
}
