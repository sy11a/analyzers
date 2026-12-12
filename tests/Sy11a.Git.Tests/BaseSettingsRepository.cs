namespace Sy11a.Git.Tests;

/// <summary>
/// A repository whose base commit holds the settings file of the base and the files that settings names: the base settings of
/// SYG0106 are read through the gate's own object reads (issue #975), so a test of them needs a real repository - a process
/// start makes a test large (case 0002 R-025). The repository lives under the temp path and is removed on dispose.
/// </summary>
internal sealed class BaseSettingsRepository : IDisposable
{
    private const string SettingsFile = "sy11a-analyzers.json";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private BaseSettingsRepository(GitFixture fixture, string baseSha)
    {
        Fixture = fixture;
        BaseSha = baseSha;
    }

    /// <summary>
    /// The root of the repository: the root the rules read the git objects of.
    /// </summary>
    public string Root => Fixture.WorkDirectory;

    /// <summary>
    /// The git repository itself, for a test that commits on top of the base.
    /// </summary>
    public GitFixture Fixture { get; }

    /// <summary>
    /// The object id of the base commit - the commit whose settings file the rule reads.
    /// </summary>
    public string BaseSha { get; }

    /// <summary>
    /// A repository whose base commit holds the given settings file (none at all when it is null) and the files it names: the
    /// paths the settings of the section name as files must exist, or the settings do not load.
    /// </summary>
    public static async Task<BaseSettingsRepository> CreateAsync(string? baseSettings, params string[] alsoHeld)
    {
        GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        string baseSha = (await fixture.GitAsync(Token, "rev-parse", "HEAD")).Trim();
        foreach (string path in alsoHeld)
        {
            baseSha = await fixture.CommitFileAsync(path, "{}", "chore: a file of the base", Token);
        }

        if (baseSettings is not null)
        {
            baseSha = await fixture.CommitFileAsync(SettingsFile, baseSettings, "chore: the settings of the base", Token);
        }

        return new BaseSettingsRepository(fixture, baseSha);
    }

    public void Dispose() => Fixture.Dispose();
}
