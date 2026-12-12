using System.Text;

namespace Sy11a.Deps.Tests;

/// <summary>
/// Puts files into the work tree of a <see cref="TempRepository"/> and commits them: text, bytes, symbolic links and a gitlink.
/// The generated <c>artifacts</c> directory of a run is never committed.
/// </summary>
internal static class RepositoryFiles
{
    private const string AnyOid = "1111111111111111111111111111111111111111";

    /// <summary>
    /// Writes a UTF-8 text file (no byte order mark) under the work tree, creating its directories.
    /// </summary>
    public static void Write(TempRepository repository, string path, string text)
        => WriteBytes(repository, path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text));

    public static void WriteBytes(TempRepository repository, string path, byte[] bytes)
    {
        string full = FullPath(repository, path);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    /// <summary>
    /// Plants a symbolic link at the path that points at the target (a path as written, not resolved).
    /// </summary>
    public static void Link(TempRepository repository, string path, string target)
    {
        string full = FullPath(repository, path);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        _ = File.CreateSymbolicLink(full, target);
    }

    /// <summary>
    /// Stages everything but <c>artifacts</c> and commits it with the message, an empty change included.
    /// </summary>
    public static async Task CommitAsync(TempRepository repository, string message, CancellationToken cancellationToken)
    {
        await StageAsync(repository, cancellationToken);
        await CommitStagedAsync(repository, message, cancellationToken);
    }

    /// <summary>
    /// Stages the work tree as it is, <c>artifacts</c> excepted; a path the work tree lacks is staged as removed.
    /// </summary>
    public static async Task StageAsync(TempRepository repository, CancellationToken cancellationToken)
        => _ = await GitCli.RunAsync(repository.WorkDirectory, cancellationToken, "add", "-A", "--", ".", ":(exclude)artifacts");

    /// <summary>
    /// Commits what is staged with the message, an empty change included.
    /// </summary>
    public static async Task CommitStagedAsync(TempRepository repository, string message, CancellationToken cancellationToken)
        => _ = await GitCli.RunAsync(repository.WorkDirectory, cancellationToken, "commit", "--quiet", "--allow-empty", "-m", message);

    /// <summary>
    /// Stages a gitlink (a submodule entry, mode 160000) at the path, to be committed with <see cref="CommitStagedAsync(TempRepository, string, CancellationToken)"/> (a later <see cref="StageAsync"/> would stage it as removed).
    /// </summary>
    public static async Task StageGitlinkAsync(TempRepository repository, string path, CancellationToken cancellationToken)
    {
        _ = await GitCli.RunAsync(
            repository.WorkDirectory, cancellationToken, "update-index", "--add", "--cacheinfo", "160000," + AnyOid + "," + path);
    }

    /// <summary>
    /// A repository whose HEAD holds the given files.
    /// </summary>
    public static async Task<TempRepository> CreateAsync(IReadOnlyDictionary<string, string> files, CancellationToken cancellationToken)
    {
        TempRepository repository = await TempRepository.CreateAsync(cancellationToken);
        foreach ((string path, string text) in files)
        {
            Write(repository, path, text);
        }

        await CommitAsync(repository, "files", cancellationToken);
        return repository;
    }

    /// <summary>
    /// A repository whose HEAD holds the given files (path, text); a path named twice is refused, as a dictionary refuses it.
    /// </summary>
    public static async Task<TempRepository> CreateAsync(CancellationToken cancellationToken, params (string Path, string Text)[] files)
    {
        Dictionary<string, string> byPath = files.ToDictionary(f => f.Path, f => f.Text, StringComparer.Ordinal);
        TempRepository repository = await TempRepository.CreateAsync(cancellationToken);
        foreach ((string path, string text) in byPath)
        {
            Write(repository, path, text);
        }

        await CommitAsync(repository, "files", cancellationToken);
        return repository;
    }

    /// <summary>
    /// The object id HEAD names.
    /// </summary>
    public static async Task<string> HeadAsync(TempRepository repository, CancellationToken cancellationToken)
        => (await GitCli.RunAsync(repository.WorkDirectory, cancellationToken, "rev-parse", "HEAD")).Trim();

    private static string FullPath(TempRepository repository, string path)
        => Path.Combine(repository.WorkDirectory, path.Replace('/', Path.DirectorySeparatorChar));
}
