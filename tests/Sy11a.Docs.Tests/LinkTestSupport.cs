using System.Globalization;

namespace Sy11a.Docs.Tests;

// The constants and helpers that the tests of the directory link listing share (#781).
internal static class LinkTestSupport
{
    internal const string Rule = "SYD0003";
    internal const string Agents = "AGENTS.md=# Agents\n";
    internal const string Symlink = "120000";
    internal const string Regular = "100644";
    internal const string Gitlink = "160000";
    internal const int Bound = 100_000;
    internal const string LimitMessage = "the directory links of the repository list more than 100,000 paths or more than 33,554,432 characters; the gate does not truncate the listing (#781)";

    internal static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    internal static string Sized(string path, int bytes) => path + " (" + Number(bytes) + ")";

    // The message of SYD0003 for a start set of the bytes over the default budget of 32,768, on the path.
    internal static string Over(string path, int total, params string[] largest)
    {
        int tokens = (int)Math.Round(total * 0.38, MidpointRounding.AwayFromZero);
        return Rule + " " + path + ":1: the Claude Code start set is " + Number(total) + " bytes (about " + Number(tokens) + " tokens), over the budget of 32768 bytes; largest: " + string.Join(", ", largest);
    }

    internal static string Tracked(string path, int bytes) => path + "=" + StartSetCheckTests.Text(bytes);

    // The results of the run without the ones on the paths, as "rule path line".
    internal static string[] ResultsExcept(CheckedRepository outcome, params string[] paths)
        => [.. outcome.Results().Where(result => !paths.Any(path => result.Contains(" " + path + " ", StringComparison.Ordinal)))];

    // The time a full check of a link fixture gets: a walk that runs over the bound would hang, and the wait for the run fails instead.
    internal static TimeSpan CheckTimeBound { get; } = TimeSpan.FromMinutes(2);

    internal static void AssertStopped(DocsRun run, bool stops)
    {
        if (!stops)
        {
            Assert.DoesNotContain("SY-LINKS", run.Output + run.Error, StringComparison.Ordinal);
            Assert.NotEqual(2, run.ExitCode);
            return;
        }

        run.AssertFailed("SY-LINKS", LimitMessage);
        run.AssertErrorSarif("SY-LINKS");
        Assert.Contains(LimitMessage, run.Output, StringComparison.Ordinal);
        Assert.Contains(LimitMessage, System.IO.File.ReadAllText(run.SarifPath!), StringComparison.Ordinal);
    }
}
