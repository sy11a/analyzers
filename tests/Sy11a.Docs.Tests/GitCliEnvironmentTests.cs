using Sy11a.Docs.Repository;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The git the docs gate's client starts carries the shared gate environment (#893): no lazy fetch, no replace objects, no
/// prompt, no protocol allowed, and <c>protocol.allow=never</c> on its command line. Seen through the real git: an alias that
/// prints the environment git hands its commands, and <c>git config --get</c>. The test sets environment variables of this
/// process and puts them back, so it shares the collection that nothing runs beside. POSIX shell only (the alias).
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitCliEnvironmentTests : IDisposable
{
    private static readonly string[] _inherited =
    [
        "GIT_NO_LAZY_FETCH", "GIT_NO_REPLACE_OBJECTS", "GIT_TERMINAL_PROMPT", "GIT_ALLOW_PROTOCOL", "GIT_PROTOCOL_FROM_USER",
    ];

    private readonly Dictionary<string, string?> _saved = _inherited.ToDictionary(name => name, name => Environment.GetEnvironmentVariable(name), StringComparer.Ordinal);

    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-docs-gitcli-env-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (KeyValuePair<string, string?> variable in _saved)
        {
            Environment.SetEnvironmentVariable(variable.Key, variable.Value);
        }

        PlantedGit.RemoveQuietly(_base);
    }

    [Fact]
    public async Task TheStartedGitHasTheGateEnvironmentOverWhatWasInheritedAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the alias runs a POSIX shell");
        Environment.SetEnvironmentVariable("GIT_NO_LAZY_FETCH", "0");
        Environment.SetEnvironmentVariable("GIT_NO_REPLACE_OBJECTS", "0");
        Environment.SetEnvironmentVariable("GIT_TERMINAL_PROMPT", "1");
        Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "file:ext");
        Environment.SetEnvironmentVariable("GIT_PROTOCOL_FROM_USER", "1");

        string output = await new GitCli(_base).RunAsync(["-c", "alias.sy11aenv=!env", "sy11aenv"], Token);

        string[] lines = output.Split('\n');
        Assert.Contains("GIT_NO_LAZY_FETCH=1", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_NO_REPLACE_OBJECTS=1", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_TERMINAL_PROMPT=0", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_ALLOW_PROTOCOL=", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_PROTOCOL_FROM_USER=0", lines, StringComparer.Ordinal);
    }

    [Fact]
    public async Task TheStartedGitHasProtocolAllowNeverOnItsCommandLineAsync()
    {
        string output = await new GitCli(_base).RunAsync(["config", "--get", "protocol.allow"], Token);

        Assert.Equal("never\n", output);
    }
}
