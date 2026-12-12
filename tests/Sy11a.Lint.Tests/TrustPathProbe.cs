using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The lint-time probe of the trust-path rule (msbuild mode, and the tests of the rule itself): TrustPathPrefixes.Agree decides the collapse.
/// </summary>
internal static class TrustPathProbe
{
    public static string Of(string value, string? projectDirectory) =>
        BuildEvidencePaths.NormalizeTrustPath(value, projectDirectory, p => TrustPathPrefixes.Agree(p));
}
