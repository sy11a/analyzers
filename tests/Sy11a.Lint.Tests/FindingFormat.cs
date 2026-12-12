using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Lint.Tests;

internal static class FindingFormat
{
    public const string OutsideSuffix = " (set outside the repository's build files)";

    public static string Where(Finding finding) =>
        string.Create(CultureInfo.InvariantCulture, $"{finding.Path}:{finding.StartLine}:{finding.StartColumn}");
}
