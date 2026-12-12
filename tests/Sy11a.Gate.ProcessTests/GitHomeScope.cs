namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The test-owned home of a row that runs real git through <see cref="Sy11a.Gate.Affected.GitChanges"/>: a fresh base folder
/// (its real path) with an empty <c>home</c>, <c>HOME</c> pointed at it, <c>XDG_CONFIG_HOME</c> at the home or at a folder of
/// its own beside it, and <c>TMPDIR</c> at <c>home/tmp</c> - the pairing-moves read makes its temp root under TMPDIR, which
/// must lie under $HOME or /tmp (#1422). The variables, the <c>PATH</c> and the current directory are put back and the base
/// folder is removed on dispose. For the rows of <see cref="ProcessStateGroup"/> only.
/// </summary>
internal sealed class GitHomeScope : IDisposable
{
    private readonly ProcessStateScope _state = new("HOME", "XDG_CONFIG_HOME", "TMPDIR");

    /// <summary>
    /// Creates the folders and sets the variables; with <paramref name="configHomeName"/> the config home is that folder beside
    /// the home, otherwise the home itself.
    /// </summary>
    public GitHomeScope(string prefix, string? configHomeName = null)
    {
        Base = RealPath.Of(Directory.CreateTempSubdirectory(prefix).FullName);
        Home = Directory.CreateDirectory(Path.Combine(Base, "home")).FullName;
        ConfigHome = configHomeName is null ? Home : Directory.CreateDirectory(Path.Combine(Base, configHomeName)).FullName;
        Environment.SetEnvironmentVariable("HOME", Home);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", ConfigHome);
        Environment.SetEnvironmentVariable("TMPDIR", Directory.CreateDirectory(Path.Combine(Home, "tmp")).FullName);
    }

    public string Base { get; }

    public string Home { get; }

    public string ConfigHome { get; }

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(Base);
    }
}
