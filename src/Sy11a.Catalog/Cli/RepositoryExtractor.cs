using System.Diagnostics;
using System.Security;
using System.Text.RegularExpressions;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Catalog.Cli;

internal static partial class RepositoryExtractor
{
    // gitDirectory: the gate-owned bare repository of a pinned fetch (#913),
    // named to git by GIT_DIR on the filter-driver read and the archive, so
    // neither depends on discovery (safe.bareRepository=explicit); null for
    // a clone, which git discovers from its working directory.
    public static async Task<int> ExtractRepoAsync(
        CorpusRepositoryEntry entry, string commitSha, string copyRoot, string? gitDirectory, CancellationToken cancellationToken)
    {
        string archivePath = Path.Combine(Path.GetTempPath(), "sy11a-audit-" + Guid.NewGuid().ToString("N") + ".tar");

        int archiveExit = await CreateGitArchiveAsync(entry, commitSha, archivePath, gitDirectory, cancellationToken).ConfigureAwait(false);
        if (archiveExit is not 0)
        {
            DeleteArchiveFile(archivePath);
            return archiveExit;
        }

        return await ExtractArchiveAsync(archivePath, copyRoot, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> CreateGitArchiveAsync(
        CorpusRepositoryEntry entry, string commitSha, string archivePath, string? gitDirectory, CancellationToken cancellationToken)
    {
        SandboxProgramResolution git = GitExecutable.ResolveTrusted(entry.Path);
        if (git.Path is not { } gitPath)
        {
            await Console.Error.WriteLineAsync(
                "git archive failed: " + (git.Refused ?? "git was not found on an absolute PATH entry outside the repository"),
                cancellationToken).ConfigureAwait(false);
            return -1;
        }

        // The corpus repository under extraction names filter drivers in
        // its .gitattributes and defines their programs in its config
        // (#911); git archive runs the smudge program when it converts a
        // blob to the work-tree form. Every driver the config names is
        // defused first, so the archive holds the blobs as stored. A read
        // that fails aborts the extraction: never a silent skip, which
        // would archive through the drivers' programs. The read runs the
        // git of the bounded runner (resolved with the ownership check);
        // the archive below runs the git resolved here.
        string[]? filterDriverSettings = await TryReadFilterDriverSettingsAsync(entry.Path!, gitDirectory, cancellationToken)
            .ConfigureAwait(false);
        if (filterDriverSettings is null)
        {
            return -1;
        }

        ProcessStartInfo archivePsi = ArchiveStartInfo(gitPath, entry.Path!, gitDirectory, filterDriverSettings, commitSha);

        FileStream archiveStream = File.Create(archivePath);
        try
        {
            using Process archiveProcess = new() { StartInfo = archivePsi };
            try
            {
                _ = archiveProcess.Start();
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // The catch reports a failure, so the line carries no token.
                await Console.Error.WriteLineAsync($"git archive failed: could not start git: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
                return -1;
            }

            Task<string> archiveErrTask =
                archiveProcess.StandardError.ReadToEndAsync(cancellationToken);
            await archiveProcess.StandardOutput.BaseStream.CopyToAsync(archiveStream, cancellationToken).ConfigureAwait(false);
            string archiveErr = await archiveErrTask.ConfigureAwait(false);
            await archiveProcess.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (archiveProcess.ExitCode is not 0)
            {
                await Console.Error.WriteLineAsync($"git archive failed: {archiveErr.Trim()}", cancellationToken).ConfigureAwait(false);
                return archiveProcess.ExitCode;
            }
            return 0;
        }
        finally
        {
            await archiveStream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static ProcessStartInfo ArchiveStartInfo(
        string gitPath, string repositoryPath, string? gitDirectory, IReadOnlyList<string> filterDriverSettings, string commitSha)
    {
        ProcessStartInfo archivePsi = new(gitPath)
        {
            WorkingDirectory = repositoryPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string setting in filterDriverSettings)
        {
            archivePsi.ArgumentList.Add("-c");
            archivePsi.ArgumentList.Add(setting);
        }
        archivePsi.ArgumentList.Add("archive");
        archivePsi.ArgumentList.Add("--format=tar");
        archivePsi.ArgumentList.Add(commitSha);
        GitEnvironment.Apply(archivePsi, repositoryPath);
        if (gitDirectory is not null)
        {
            archivePsi.Environment["GIT_DIR"] = gitDirectory;
        }
        return archivePsi;
    }

    // The filter-driver settings of the repository about to be archived,
    // or null when the read failed (the error is written here): the
    // extraction is abandoned rather than archived through the drivers'
    // programs.
    private static async Task<string[]?> TryReadFilterDriverSettingsAsync(
        string repositoryPath, string? gitDirectory, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<string> settings =
                await GitFilterDrivers.NeutralizingArgumentsAsync(repositoryPath, gitDirectory, cancellationToken)
                    .ConfigureAwait(false);
            return [.. settings];
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            await Console.Error.WriteLineAsync($"reading the filter drivers of {repositoryPath} failed: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
    }

    // tar is started by its resolved full path (#951), which must pass the
    // root-owned, unwritable ownership check of the sandbox program (#979): the extraction's
    // working directory is the copy of the repository under check, and a
    // bare `tar` would be searched on the gate's own PATH, whose empty,
    // relative or in-repository entries run a tar committed in the very
    // tree being extracted. No trusted PATH entry holding tar is the
    // step's own failure report (stderr + a nonzero exit), never a fall
    // back to the bare name. tar may look programs up itself by name —
    // gzip for a compressed archive — so its PATH is GitEnvironment's
    // SafePath of the copy root, with the sentinel an empty answer
    // becomes (#921): it runs outside any sandbox.
    private static async Task<int> ExtractArchiveAsync(
        string archivePath, string copyRoot, CancellationToken cancellationToken)
    {
        SandboxProgramResolution tar = SandboxProgramTrust.Resolve("tar", copyRoot, "tar executable");
        if (tar.Path is not { } tarPath)
        {
            // Refused by the ownership check (#979: a tar planted in a
            // user-writable PATH directory would run with the extractor's
            // privileges) or found on no trusted PATH entry: both are the
            // step's own failure report, never a start of anything.
            await Console.Error.WriteLineAsync(
                "tar extract failed: " + (tar.Refused
                    ?? "tar was not found on a trusted PATH entry outside the repository"),
                cancellationToken).ConfigureAwait(false);
            DeleteArchiveFile(archivePath);
            return -1;
        }

        ProcessStartInfo tarPsi = new(tarPath)
        {
            WorkingDirectory = copyRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        tarPsi.ArgumentList.Add("-xf");
        tarPsi.ArgumentList.Add(archivePath);
        tarPsi.ArgumentList.Add("-C");
        tarPsi.ArgumentList.Add(copyRoot);
        GitEnvironment.ApplyPath(tarPsi, copyRoot);

        int tarExit;
        string tarErr;
        using (Process tarProcess = new() { StartInfo = tarPsi })
        {
            _ = tarProcess.Start();
            tarErr = await tarProcess.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await tarProcess.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            tarExit = tarProcess.ExitCode;
        }

        if (tarExit is not 0)
        {
            await Console.Error.WriteLineAsync($"tar extract failed: {tarErr.Trim()}", cancellationToken).ConfigureAwait(false);
        }

        DeleteArchiveFile(archivePath);
        return tarExit;
    }

    public static int StripRepoSeverityLines(string copyRoot)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(copyRoot, ".editorconfig", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(copyRoot, "*.globalconfig", SearchOption.AllDirectories));
        }
        catch (DirectoryNotFoundException)
        {
            return 0;
        }

        int removed = 0;
        foreach (string path in files)
        {
            removed += StripSeverityLinesFromFile(path);
        }
        return removed;
    }

    private static int StripSeverityLinesFromFile(string path)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }

        int removed = 0;
        List<string> kept = [with(lines.Length)];
        foreach (string line in lines)
        {
            if (SeverityLineRegex.IsMatch(line))
            {
                removed++;
                continue;
            }
            kept.Add(line);
        }
        try
        {
            File.WriteAllLines(path, kept);
        }
        catch (IOException)
        {
            // Best-effort rewrite of stripped editorconfig/globalconfig; keep going.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort rewrite of stripped editorconfig/globalconfig; keep going.
        }
        return removed;
    }

    public static void DeleteTempRoot(string tempRoot)
    {
        try
        {
            Directory.Delete(tempRoot, recursive: true);
        }
        catch (Exception ex) when (IsFileSystemCleanupFailure(ex))
        {
            // Best-effort cleanup of the audit temp root; ignore transient filesystem failures.
        }
    }

    private static void DeleteArchiveFile(string archivePath)
    {
        try
        {
            File.Delete(archivePath);
        }
        catch (Exception ex) when (IsFileSystemCleanupFailure(ex))
        {
            // Best-effort cleanup of the git-archive file; ignore transient filesystem failures.
        }
    }

    private static bool IsFileSystemCleanupFailure(Exception ex)
        => ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException;

    [GeneratedRegex(@"^\s*(?:dotnet_diagnostic\.[^|.]+\.severity|dotnet_analyzer_diagnostic\.[^|]+)\s*=\s*\S+\s*$", RegexOptions.NonBacktracking)]
    private static partial Regex SeverityLineRegex { get; }
}