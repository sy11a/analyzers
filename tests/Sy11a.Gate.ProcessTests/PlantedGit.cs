namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The fixtures of the tests that run with no usable git (#794): a repository root (a <c>.git</c> directory), a <c>PATH</c> directory with
/// no git in it, and a fake <c>git</c> script planted in a directory that leaves a marker when it runs. Linked into the test projects that
/// need them (Sy11a.Docs.Tests), so that the setup is written once.
/// </summary>
internal static class PlantedGit
{
    private static string GitName => OperatingSystem.IsWindows() ? "git.exe" : "git";

    /// <summary>
    /// The script of a fake git that leaves the marker file when it runs.
    /// </summary>
    public static string MarkerScript(string marker) => "#!/bin/sh\ntouch '" + marker + "'\n";

    /// <summary>
    /// A repository root named <paramref name="name"/> under the base directory: only its <c>.git</c> directory, no git.
    /// </summary>
    public static string CreateRepository(string baseDirectory, string name = "repo")
    {
        string repository = Path.Combine(baseDirectory, name);
        _ = Directory.CreateDirectory(Path.Combine(repository, ".git"));
        return repository;
    }

    /// <summary>
    /// An empty directory under the base directory, to be the whole <c>PATH</c>: it holds no git.
    /// </summary>
    public static string CreateEmptyBin(string baseDirectory)
        => Directory.CreateDirectory(Path.Combine(baseDirectory, "empty-bin")).FullName;

    /// <summary>
    /// Writes the fake git with the given script into the directory (created when it is missing) and returns its path.
    /// </summary>
    public static string Plant(string directory, string script)
    {
        _ = Directory.CreateDirectory(directory);
        string git = Path.Combine(directory, GitName);
        File.WriteAllText(git, script);
        MakeExecutable(git);
        return git;
    }

    /// <summary>
    /// Writes the fake git with the given script into the directory (created when it is missing) and returns its path.
    /// </summary>
    public static async Task<string> PlantAsync(string directory, string script, CancellationToken token)
    {
        _ = Directory.CreateDirectory(directory);
        string git = Path.Combine(directory, GitName);
        await File.WriteAllTextAsync(git, script, token);
        MakeExecutable(git);
        return git;
    }

    /// <summary>
    /// A repository root whose <c>bin</c> directory holds a fake git that leaves a marker when it runs: the bin directory (the
    /// <c>PATH</c> to set) and the marker file that must not appear.
    /// </summary>
    public static async Task<(string Repository, string Bin, string Marker)> PlantInRepositoryAsync(string baseDirectory, CancellationToken token)
    {
        string repository = CreateRepository(baseDirectory);
        string bin = Path.Combine(repository, "bin");
        string marker = Path.Combine(baseDirectory, "planted-git-ran");
        _ = await PlantAsync(bin, MarkerScript(marker), token);
        return (repository, bin, marker);
    }

    /// <summary>
    /// Removes the directory with everything in it; a removal that fails is not a failure of the test.
    /// </summary>
    public static void RemoveQuietly(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void MakeExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
