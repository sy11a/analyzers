using System.Globalization;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// The attempt loop of the packed-tool fixture (#1051): pack and install, compare, and when the installed policy package
/// does not match the installed tool's embedded closure, reset and go again.
/// </summary>
internal static class ConsistentPack
{
    /// <summary>
    /// Runs <paramref name="steps"/> up to <paramref name="attempts"/> times. It returns at the first attempt whose
    /// mismatch list is empty, resets between attempts (never after the last),
    /// and fails naming the mismatches of the last attempt when none matched.
    /// </summary>
    internal static async Task RunAsync(
        int attempts,
        IPackAttempts steps,
        CancellationToken cancellationToken)
    {
        List<string> mismatches = [];
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            await steps.PackAndInstallAsync(cancellationToken);
            mismatches = steps.FindMismatches();
            if (mismatches.Count is 0)
            {
                return;
            }

            if (attempt < attempts)
            {
                steps.Reset();
            }
        }

        Assert.Fail(
            string.Create(CultureInfo.InvariantCulture, $"the installed policy package never matched the installed tool's embedded closure in {attempts} pack attempts (a concurrent build of the Release siblings?): ")
            + string.Join("; ", mismatches));
    }
}
