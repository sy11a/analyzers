using System.Diagnostics;
using System.Globalization;
using Sy11a.Gate.GitProcess;
using Sy11a.Git.Rules;
using Sy11a.Lint.Tests;

namespace Sy11a.Git.Tests;

/// <summary>
/// The SYG0114 matcher against git's own answer (0010 R-068, C-13): each layout of <c>.gitignore</c> files is written into a
/// real work tree, each probe directory is created on disk, and git's own <c>check-ignore --no-index</c>, with
/// <c>core.excludesFile=/dev/null</c> and an empty <c>.git/info/exclude</c>, must answer as the matcher of the rule does.
/// The probe is the existing directory without a trailing slash: that is how git sees a directory while it walks the tree (a
/// trailing slash on a path makes check-ignore match the text <c>bin/</c>, so <c>bin/*</c> would cover it).
/// </summary>
public sealed class GitIgnoreRulesDifferentialTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A layout is "path=text" pairs separated by '|'; the probes are directories separated by ','.
    [Theory]
    [InlineData(".gitignore=bin/\n", "bin,src/App/bin,binx/bin,src/bin2,src/obj")]
    [InlineData(".gitignore=/bin/\n", "bin,src/bin")]
    [InlineData(".gitignore=*.log\n", "src/App/bin,src/App/obj")]
    [InlineData(".gitignore=bin/\n!bin/\n", "bin,src/bin")]
    [InlineData(".gitignore=!bin/\nbin/\n", "bin,src/bin")]
    [InlineData(".gitignore=bin/\n|src/.gitignore=!bin/\n", "src/App/bin,src/bin,tools/bin,bin")]
    [InlineData("src/.gitignore=bin/\n", "src/App/bin,src/bin,test/bin,bin")]
    [InlineData(".gitignore=src/\n!src/App/bin/\n", "src,src/App/bin")]
    [InlineData(".gitignore=src/\n|src/App/.gitignore=!bin/\n", "src/App/bin")]
    [InlineData(".gitignore=src/*\n!src/App/\n", "src/App,src/App/bin,src/Lib/bin")]
    [InlineData(".gitignore=src/**\n!src/App/bin/\n", "src/App/bin")]
    [InlineData(".gitignore=bin\n", "bin,src/bin")]
    [InlineData(".gitignore=Bin/\n", "bin,Bin")]
    [InlineData(".gitignore=src/bin\n", "src/bin,a/src/bin")]
    [InlineData(".gitignore=**/obj\n", "obj,a/b/obj")]
    [InlineData(".gitignore=src/**/bin/\n", "src/bin,src/a/b/bin,bin")]
    [InlineData(".gitignore=*/bin/\n", "src/bin,src/a/bin")]
    [InlineData(".gitignore=bin/**\n", "bin,src/bin")]
    [InlineData(".gitignore=bin/  \n", "bin")]
    [InlineData(".gitignore=bin\\ \n", "bin")]
    [InlineData(".gitignore=#bin/\n\\#bin/\n", "bin,#bin")]
    [InlineData(".gitignore=b?n/\n[o]bj/\n", "bin,ban,obj,bn")]
    [InlineData(".gitignore=[!a]in/\n", "bin,ain")]
    [InlineData(".gitignore=bin/\r\nobj/\r\n", "bin,obj")]
    [InlineData(".gitignore=\uFEFFbin/\n", "bin")]
    [InlineData(".gitignore=node_modules/\n|web/.gitignore=/node_modules/\n!/node_modules/\n", "web/node_modules,node_modules,web/app/node_modules")]
    [InlineData(".gitignore=*\n!*/\n", "bin,src/bin")]
    [InlineData(".gitignore=bin/\n!src/App/bin/\n", "src/App/bin,src/Lib/bin")]
    [InlineData(".gitignore=TestResults/\n.vs/\npackages/\npublish/\n", "TestResults,src/T/TestResults,.vs,packages,a/publish")]
    public async Task The_matcher_answers_as_git_check_ignore_doesAsync(string layout, string probes)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the oracle turns the user's excludes file off with /dev/null");
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        _ = Directory.CreateDirectory(Path.Combine(fixture.WorkDirectory, ".git", "info"));
        await File.WriteAllTextAsync(Path.Combine(fixture.WorkDirectory, ".git", "info", "exclude"), string.Empty, Token);
        List<GitIgnorePattern> patterns = [];
        foreach (string file in layout.Split('|'))
        {
            int equals = file.IndexOf('=', StringComparison.Ordinal);
            string path = file[..equals];
            string text = file[(equals + 1)..];
            await File.WriteAllTextAsync(fixture.CreatedPath(path), text, Token);
            int slash = path.LastIndexOf('/', StringComparison.Ordinal);
            patterns.AddRange(GitIgnorePattern.Parse(slash < 0 ? string.Empty : path[..slash], text));
        }

        GitIgnoreRules rules = new(patterns);
        string[] directories = probes.Split(',');
        Assert.NotEmpty(directories);
        foreach (string directory in directories)
        {
            _ = Directory.CreateDirectory(Path.Combine(fixture.WorkDirectory, directory));
            bool git = await GitIgnoresAsync(fixture, directory);

            Assert.True(git == rules.IsIgnoredDirectory(directory), $"layout {layout.ReplaceLineEndings("\\n")}: git says {directory} is {(git ? string.Empty : "not ")}ignored");
        }
    }

    // git's own answer: exit 0 is ignored, exit 1 is not; anything else is a broken oracle and fails the test.
    private static async Task<bool> GitIgnoresAsync(GitFixture fixture, string directory)
    {
        ProcessStartInfo startInfo = ChildProcess.StartInfo(
            "git",
            fixture.WorkDirectory,
            ["-c", "core.excludesFile=/dev/null", "check-ignore", "--no-index", "-q", "--", directory]);
        GitEnvironment.ApplyEnvironment(startInfo, fixture.WorkDirectory);
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["HOME"] = fixture.SideDirectory;
        startInfo.Environment["XDG_CONFIG_HOME"] = fixture.SideDirectory;

        (int exitCode, _, string error) = await ChildProcess.RunToEndAsync(startInfo, "git check-ignore " + directory, TierTimeout.CommandBound, Token);
        Assert.True(exitCode is 0 or 1, string.Create(CultureInfo.InvariantCulture, $"git check-ignore {directory} exited {exitCode}: {error}"));
        return exitCode is 0;
    }
}
