using Sy11a.Git.Inputs;

namespace Sy11a.Git.Tests;

/// <summary>
/// The assertions the CLI test classes of the gate share: a usage error is exit 2 with a <c>SYG-USAGE</c> problem in the SARIF,
/// and the only gh calls the gate makes are reads of a pull request.
/// </summary>
internal static class CliAsserts
{
    public static void UsageError(GitRun run, GitFixture fixture)
    {
        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYG-USAGE", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);
    }

    // R-005: the only gh calls the gate makes are reads of a pull request, and the stub was called at all (a gh that never
    // ran must not pass a test that checks what it was asked).
    public static void OnlyPullRequestReads(StubGh gh)
    {
        Assert.NotEmpty(gh.Calls);
        foreach (IReadOnlyList<string> call in gh.Calls)
        {
            Assert.Equal(["pr", "view"], call.Take(2), StringComparer.Ordinal);
            Assert.Equal(5, call.Count);
            Assert.All(call[2], digit => Assert.True(char.IsAsciiDigit(digit)));
            Assert.Equal("--json", call[3]);
            Assert.Equal(GhCliReader.PullRequestFields, call[4]);
        }
    }
}
