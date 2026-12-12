using System.CommandLine;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli;

// R-043 (0005 step 5 T3, MVP): `sy11a-lint bump <version> [target]` for the current
// repository only. Rewrites the Sy11a.Analyzers pin in Directory.Packages.props (found
// by walking up from the target), installs the matching Sy11a.Templates into the
// user's `dotnet new` store with the trusted dotnet, and then runs `check --full`
// through the same code path as the check command. Every failure is one stderr line
// and exit 2. A failed install can uninstall the templates that were installed before,
// so bump reinstalls the version the pin still has.
//
// The command lives in Sy11a.Lint.Cli (the LintCli architecture layer), not in a Bump
// namespace: the gate's IDE0130 pins namespaces to folders, and Cli -> Bump -> Cli
// would be a namespace cycle (SYA0003), which no architecture.yaml edit can fix.
internal static class BumpCommand
{
    private const string PackagesPropsFileName = "Directory.Packages.props";

    // The bound of the props read: a central package file is kilobytes;
    // anything past this is no file the bump should hold in memory.
    private const long MaxPackagesPropsBytes = 16L * 1024 * 1024;

    // The bump's action: the body of the run, with the parse's own values
    // read inside it. The body lives in the lambda the command line takes,
    // so the action is the flow and not a forwarder.
    internal static Func<ParseResult, CancellationToken, Task<int>> Invocation(Argument<string> version, Argument<string?> target)
    {
        return async (parseResult, cancellationToken) =>
        {
            string versionValue = parseResult.GetValue(version)!;
            string? targetValue = parseResult.GetValue(target);

            // SY-POLICYVERSION: the tool's own package version and the version it pins must
            // match, so the embedded globalconfig hashes and the pin stay one release.
            string ownVersion = AuditedSdk.PackageVersion;
            if (!string.Equals(versionValue, ownVersion, StringComparison.Ordinal))
            {
                await Console.Error.WriteLineAsync(
                    $"sy11a-lint: this sy11a-lint is {ownVersion}; update it to {versionValue} first (dotnet tool update -g Sy11a.Lint --version {versionValue}), then rerun bump",
                    cancellationToken).ConfigureAwait(false);
                return 2;
            }

            targetValue ??= Directory.GetCurrentDirectory();
            string targetFullPath = Path.GetFullPath(targetValue);
            if (!Directory.Exists(targetFullPath))
            {
                await Console.Error.WriteLineAsync($"sy11a-lint: target not found: {targetValue}", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            string? packagesPropsPath = FindPackagesProps(targetFullPath);
            if (packagesPropsPath is null)
            {
                await Console.Error.WriteLineAsync($"sy11a-lint: no {PackagesPropsFileName} found above {targetFullPath}", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            // The run's own tree: the gate's private roots stand under it when the
            // home cannot give one (the cold home under the world-writable temp
            // directory), and it dies with the command. It is created under
            // the resolved TMPDIR, the same as the check's (#1379).
            if (RunTempRootPlacement.TempDirectoryForRun(Path.GetTempPath(), out string tempDirectory) is { } tempDirectoryRefusal)
            {
                await Console.Error.WriteLineAsync($"SY-SANDBOX: {tempDirectoryRefusal}", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            string tempRoot = CheckCommand.CreateTempRoot(tempDirectory);

            // #1391: the host-side children get the resolved TMPDIR.
            using IDisposable childTempDirectory = GateEnvironment.UseRunTempDirectory(tempDirectory);
            try
            {
                return await PinAndCheckAsync(versionValue, packagesPropsPath, targetFullPath, tempRoot, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                RunTargetsCopy.DeleteRunRoot(tempRoot);
            }
        };
    }

    private static async Task<int> PinAndCheckAsync(
        string version,
        string packagesPropsPath,
        string targetFullPath,
        string tempRoot,
        CancellationToken cancellationToken)
    {
        // The Directory.Packages.props pin lives at the repository root (central package
        // management), so its directory is the working directory for the install and the
        // repository the trust roots are resolved against.
        string repositoryRoot = Path.GetDirectoryName(packagesPropsPath)!;
        if (await ReadAndRewritePinAsync(packagesPropsPath, repositoryRoot, version).ConfigureAwait(false) is not { } pinned)
        {
            return 2;
        }

        (PackagePin.Outcome.Rewritten rewritten, bool hasBom) = pinned;

        // The rewrite is only in memory so far; trust resolution and the template
        // install run before the file is written, so a failed install leaves
        // Directory.Packages.props untouched.
        TrustRoots trust;
        string dotnetPath;
        try
        {
            trust = await TrustRoots.ResolveAsync(repositoryRoot, repositoryRoot, tempRoot, cancellationToken).ConfigureAwait(false);
            dotnetPath = TrustRoots.ResolveTrustedDotnetPath(trust.NetCoreRoot);
        }
        catch (TrustFailureException ex)
        {
            // The catch reports a failure, so the line carries no token:
            // it must reach the operator even when the run was cancelled.
            await Console.Error.WriteLineAsync($"sy11a-lint: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        BuildProcessResult install = await InstallTemplatesAsync(dotnetPath, version, repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (install.ExitCode is not 0)
        {
            await ReportFailedInstallAsync(install, version, rewritten.OldVersion, dotnetPath, repositoryRoot, cancellationToken).ConfigureAwait(false);
            return 2;
        }

        // #880: the rewritten pin goes through the shared link-safe write of
        // every gate: the path is walked for links below the repository root
        // and the bytes land by a rename, so a link planted in the checkout
        // cannot carry the write outside the repository. A workspace that
        // cannot hold the write is one stderr line and exit 2, like every
        // other failure of the command.
        Encoding encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasBom);
        if (WritePackagesProps(packagesPropsPath, rewritten.Text, encoding, repositoryRoot) is { } writeRefusal)
        {
            await Console.Error.WriteLineAsync($"sy11a-lint: could not write {packagesPropsPath}: {writeRefusal.Message}", CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        Console.WriteLine($"sy11a-lint: Sy11a.Analyzers {rewritten.OldVersion} -> {version} in {packagesPropsPath}");

        return await CheckCommand.RunAsync(
            targetFullPath,
            output: null,
            affected: false,
            selfPolicy: false,
            baseRefOverride: null,
            cancellationToken).ConfigureAwait(false);
    }

    // The rewritten Directory.Packages.props through the shared link-safe
    // write (#880): the original file's UTF-8 BOM, when it had one, is
    // written back in front of the text, so a manifest authored with one
    // keeps one.
    private static TreeWriteRefusal? WritePackagesProps(string path, string text, Encoding encoding, string repositoryRoot)
    {
        byte[] payload = [.. encoding.GetPreamble(), .. Encoding.UTF8.GetBytes(text)];
        return TreeReportFile.Write(path, repositoryRoot, stream => stream.Write(payload, 0, payload.Length));
    }

    // Issue #477: `dotnet new install` for a missing version first uninstalls the
    // installed Sy11a.Templates and then fails. The pin being replaced (R-040) is the
    // version of the templates that were installed, so when it differs from the version
    // that failed, reinstall it; the pin on disk was not touched.
    private static async Task ReportFailedInstallAsync(
        BuildProcessResult install,
        string version,
        string oldVersion,
        string dotnetPath,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        await Console.Error.WriteAsync(install.Output, cancellationToken).ConfigureAwait(false);
        if (string.Equals(oldVersion, version, StringComparison.Ordinal))
        {
            return;
        }

        BuildProcessResult restore = await InstallTemplatesAsync(dotnetPath, oldVersion, repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (restore.ExitCode is 0)
        {
            await Console.Error.WriteLineAsync($"sy11a-lint: Sy11a.Templates {version} could not be installed; reinstalled Sy11a.Templates {oldVersion}, the version Directory.Packages.props still pins", cancellationToken).ConfigureAwait(false);
            return;
        }

        await Console.Error.WriteAsync(restore.Output, cancellationToken).ConfigureAwait(false);
        await Console.Error.WriteLineAsync($"sy11a-lint: Sy11a.Templates {version} could not be installed, and reinstalling {oldVersion} failed too; no Sy11a templates are installed (dotnet new install Sy11a.Templates@{oldVersion})", cancellationToken).ConfigureAwait(false);
    }

    // The props file read and its pin rewritten in memory, with the BOM the
    // file had. #1220: the read is the shared link-safe read, like the
    // write: a FIFO planted at the name would block an open by path before
    // any refusal, and a link would be read through. A refused read or a
    // file without the pin is the one stderr line of the command and null.
    private static async Task<(PackagePin.Outcome.Rewritten Rewritten, bool HasBom)?> ReadAndRewritePinAsync(string packagesPropsPath, string repositoryRoot, string version)
    {
        TreeFileReadResult read = TreeFileRead.ReadRegular(packagesPropsPath, repositoryRoot, MaxPackagesPropsBytes);
        if (read.Kind is not TreeFileReadKind.Read)
        {
            await Console.Error.WriteLineAsync($"sy11a-lint: could not read {packagesPropsPath}: {read.RefusalReason(MaxPackagesPropsBytes)}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        (string text, bool hasBom) = read.Utf8Text();
        PackagePin.Outcome pin = PackagePin.Rewrite(text, version);
        if (pin is PackagePin.Outcome.Rewritten rewritten)
        {
            return (rewritten, hasBom);
        }

        await Console.Error.WriteLineAsync($"sy11a-lint: {((PackagePin.Outcome.Failed)pin).Message} in {packagesPropsPath}", CancellationToken.None).ConfigureAwait(false);
        return null;
    }

    // Walks up from the target directory to the first directory that has a
    // Directory.Packages.props; null when none does.
    private static string? FindPackagesProps(string startDirectory)
    {
        DirectoryInfo? current = new(startDirectory);
        while (current is not null)
        {
            string candidate = Path.Combine(current.FullName, PackagesPropsFileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        return null;
    }

    // `dotnet new install Sy11a.Templates@<version>` through the shared child-process
    // factory and the trusted dotnet's environment allowlist. (The `::` separator is
    // the deprecated syntax.) BuildProcess.RunAsync is
    // not used because it appends -nodeReuse:false (an MSBuild switch) to every child,
    // which `dotnet new install` would reject.
    private static async Task<BuildProcessResult> InstallTemplatesAsync(
        string dotnetPath,
        string version,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        string commandLine = $"dotnet new install Sy11a.Templates@{version}";
        ProcessStartInfo startInfo = ChildProcessStartInfo.Create(
            dotnetPath,
            ["new", "install", $"Sy11a.Templates@{version}"],
            workingDirectory);
        GateEnvironment.ApplyAllowlist(startInfo, dotnetPath);

        Process? process = null;
        try
        {
            process = await ProcessStartRetry.StartAsync(startInfo, ProcessStartRetry.SystemStart, TimeProvider.System, cancellationToken).ConfigureAwait(false);
            if (process is null)
            {
                return BuildProcess.CouldNotStart(commandLine, workingDirectory, string.Empty);
            }

            // #1481: the child's stdin is a pipe closed right here - it reads
            // end-of-file, never the caller's terminal; a failed close has
            // killed the tree and is the could-not-start answer.
            if (ChildProcessStartInfo.CloseStandardInput(process) is { } closeFailure)
            {
                return BuildProcess.CouldNotStart(commandLine, workingDirectory, closeFailure);
            }

            Task<string> standardOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> standardError = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                BuildProcess.KillProcessTree(process);
                throw;
            }

            string output = await standardOutput.ConfigureAwait(false) + await standardError.ConfigureAwait(false);
            return new BuildProcessResult(process.ExitCode, output);
        }
        catch (Win32Exception ex)
        {
            return BuildProcess.CouldNotStart(commandLine, workingDirectory, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BuildProcess.CouldNotStart(commandLine, workingDirectory, ex.Message);
        }
        finally
        {
            process?.Dispose();
        }
    }
}
