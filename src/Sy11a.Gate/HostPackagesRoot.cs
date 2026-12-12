using System.Diagnostics;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate;

// Resolves the effective NuGet global packages folder outside any
// repository so its nuget.config cannot repoint the bind at /tmp.
// Returns the raw path dotnet printed, or null.
// It lives in the Gate (#1369 S3-0) so that sy11a-arch and sy11a-test resolve the host's packages root with one resolver;
// public, because no InternalsVisibleTo grant of the gate reaches Sy11a.Arch or Sy11a.Test.
public static class HostPackagesRoot
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);

    // #1513: the NuGet packages roots a run knows, for a local gate tool's
    // store (GateToolDirectories.LocalStoreFolder): `ownRoot`, the plan's
    // own root (the lint's Trust.PackagesRoot, the arch's host root, which
    // ResolveAsync answers), the process's NUGET_PACKAGES, and NuGet's
    // default `<home>/.nuget/packages` under the plan's real $HOME (the
    // process's own when the plan has none). Raw spellings: LocalStoreFolder
    // resolves each and skips an empty or relative one.
    public static IReadOnlyList<string?> KnownRoots(string? ownRoot, string? home)
    {
        string userHome = home is { Length: > 0 } ? home : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? defaultRoot = userHome.Length > 0 ? Path.Combine(userHome, ".nuget", "packages") : null;
        return [ownRoot, Environment.GetEnvironmentVariable("NUGET_PACKAGES"), defaultRoot];
    }

    // The dotnet host the resolve runs with, or null when the host cannot be
    // resolved: the caller then skips the resolve instead of asking for the
    // packages folder of a host that is not there.
    public static string? ResolveDotnetOrNull()
    {
        try
        {
            return DotnetHost.Resolve();
        }
        catch (InvalidOperationException) { return null; }
    }

    // The resolve with the dotnet to start: the host's own in production,
    // a fake in the busy-file rows.
    public static async Task<string?> ResolveAsync(string dotnetPath, CancellationToken cancellationToken)
    {
        string tempDirectory;
        try
        {
            tempDirectory = Directory.CreateTempSubdirectory().FullName;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }

        try
        {
            ProcessStartInfo startInfo = CreateStartInfo(tempDirectory, dotnetPath);
            Process? started = await TryStartAsync(startInfo, cancellationToken).ConfigureAwait(false);
            if (started is null)
            {
                return null;
            }

            using Process process = started;

            BuildProcess.OutputCapture capture = new();
            capture.Start(process);
            if (!await WaitForExitAsync(process, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            string output = await capture.DrainAsync(process, CancellationToken.None).ConfigureAwait(false);
            if (process.ExitCode is not 0)
            {
                return null;
            }

            return ParseGlobalPackagesLine(output);
        }
        finally
        {
            try { Directory.Delete(tempDirectory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
        }
    }

    // Builds the start info for `dotnet nuget locals global-packages --list`.
    // A missing dotnet host returns null so the caller skips the bind.
    internal static ProcessStartInfo? CreateStartInfo(string workingDirectory)
    {
        string dotnetPath;
        try
        {
            dotnetPath = DotnetHost.Resolve();
        }
        catch (InvalidOperationException) { return null; }

        return CreateStartInfo(workingDirectory, dotnetPath);
    }

    internal static ProcessStartInfo CreateStartInfo(string workingDirectory, string dotnetPath)
    {
        ProcessStartInfo startInfo = new(dotnetPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        startInfo.ArgumentList.Add("nuget");
        startInfo.ArgumentList.Add("locals");
        startInfo.ArgumentList.Add("global-packages");
        startInfo.ArgumentList.Add("--list");
        // #1246: the child takes the gate's environment allowlist, not only
        // the interpreter strip: every host word outside that list is gone
        // (the loader's and the profiler's included, #1042).
        // `NUGET_PACKAGES` is on the list and the NuGet home words are copied
        // after it, so the reported root matches the build's.
        GateEnvironment.ApplyAllowlist(startInfo, dotnetPath);
        NuGetHomeWords.CopyFromHost(startInfo);
        return startInfo;
    }

    // Starts the process through the shared busy-file retry (#1222): an
    // ETXTBSY start is tried again a bounded number of times; any other start
    // failure returns null. A caller cancellation during a pause rethrows.
    private static async Task<Process?> TryStartAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        try
        {
            return await ProcessStartRetry.StartAsync(startInfo, ProcessStartRetry.SystemStart, TimeProvider.System, cancellationToken).ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    // Links the caller's token with the 30 s bound: a caller cancel
    // rethrows, a timeout returns false; both kill the process tree.
    private static async Task<bool> WaitForExitAsync(Process process, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = new(_timeout);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            BuildProcess.KillProcessTree(process);
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    // Parses the `global-packages: <path>` line out of `dotnet nuget
    // locals global-packages --list` output.
    internal static string? ParseGlobalPackagesLine(string output)
    {
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int colonAt = line.IndexOf(':', StringComparison.Ordinal);
            if (colonAt < 0)
            {
                continue;
            }

            string key = line[..colonAt].Trim();
            if (!key.EndsWith("global-packages", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string value = line[(colonAt + 1)..].Trim();
            if (value.Length > 0)
            {
                return value;
            }
        }

        return null;
    }
}
