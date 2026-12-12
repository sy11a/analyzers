using Sy11a.Gate;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// <see cref="PathHelper.ResolveFinal"/> answers null for a path it cannot resolve. A test that needs the resolved path
/// of a path that must resolve asserts that here, once, instead of at every call.
/// </summary>
internal static class ResolvedPath
{
    public static string Of(string path) => Assert.IsType<string>(PathHelper.ResolveFinal(path));
}
