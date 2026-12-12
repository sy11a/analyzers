using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Catalog.Analysis;

internal static class AnalyzerListProbe
{
    public static bool IsProbeFailure(Exception ex)
    {
        return ex is OperationCanceledException
            or InvalidOperationException or Win32Exception
            or IOException or KeyNotFoundException
            or JsonException;
    }

    // The in-tree probe project both commands read the analyzer list
    // from; its path the analysis layer owns.
    public static string ProbeProjectPath(string repositoryRoot)
        => Path.Combine(repositoryRoot, "src", "Sy11a.Catalog", "Probe", "Probe.csproj");

    // The probe as both commands (`generate`, `audit`) read it: a run
    // that fails — a failure `IsProbeFailure` lists — is a soft
    // failure, not a crash of the command. The failure comes back as
    // the message the command names on stderr; the analysis layer
    // writes to no console.
    public static async Task<(AnalyzerListProbeResult? Probe, string? Failure)> TryRunAsync(
        string repositoryRoot, CancellationToken cancellationToken)
    {
        try
        {
            AnalyzerListProbeResult probe = await RunAsync(ProbeProjectPath(repositoryRoot), repositoryRoot, cancellationToken).ConfigureAwait(false);
            return (probe, null);
        }
        catch (Exception ex) when (IsProbeFailure(ex))
        {
            return (null, ex.Message);
        }
    }

    // dotnet is started by full path (#951): the dotnet that runs this
    // tool (DotnetHost.Resolve, the runtime root — global.json still
    // decides the SDK), resolved once for both starts. Its
    // InvalidOperationException is a probe failure like the ones
    // IsProbeFailure already lists.
    public static async Task<AnalyzerListProbeResult> RunAsync(string probeProjectPath, string repositoryRoot, CancellationToken cancellationToken)
    {
        string dotnetPath = DotnetHost.Resolve();
        string sdkVersion = await ReadSdkVersionAsync(dotnetPath, repositoryRoot, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> paths = await RunMsbuildForAnalyzersAsync(dotnetPath, probeProjectPath, cancellationToken).ConfigureAwait(false);
        return new AnalyzerListProbeResult(paths, sdkVersion);
    }

    // Both starts of the probe take the catalog's closed allowlist
    // (CatalogDotnetEnvironment, #1219): no inherited MSBuild override or
    // loader word reaches the dotnet child.
    internal static ProcessStartInfo CreateVersionStartInfo(string dotnetPath, string repositoryRoot)
    {
        ProcessStartInfo startInfo = new(dotnetPath, "--version")
        {
            WorkingDirectory = repositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        CatalogDotnetEnvironment.Apply(startInfo, dotnetPath);
        return startInfo;
    }

    // Internal: the busy-file rows start it with a fake dotnet.
    internal static async Task<string> ReadSdkVersionAsync(
        string dotnetPath, string repositoryRoot, CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = CreateVersionStartInfo(dotnetPath, repositoryRoot);

        // The shared busy-file retry (#1222): an ETXTBSY start is tried again a bounded number of times.
        using Process process = await ProcessStartRetry.StartAsync(startInfo, ProcessStartRetry.SystemStart, TimeProvider.System, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Failed to start `dotnet --version`.");

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ProcessCleanup.KillTree(process);
            throw;
        }

        string output = (await stdoutTask.ConfigureAwait(false)).Trim();
        if (process.ExitCode is not 0)
        {
            throw new InvalidOperationException("`dotnet --version` failed: " + await stderrTask.ConfigureAwait(false));
        }
        if (string.IsNullOrEmpty(output))
        {
            throw new InvalidOperationException("`dotnet --version` returned an empty version string.");
        }
        return output;
    }

    // The msbuild probe runs in the tool's own process context, outside
    // any sandbox: the closed allowlist (#1219) gives it the trusted
    // dotnet folder and the system folders as PATH for the tools the
    // build looks up by name.
    internal static ProcessStartInfo CreateMsbuildStartInfo(string dotnetPath, string probeProjectPath)
    {
        List<string> arguments =
        [
            "msbuild",
            probeProjectPath,
            "-restore",
            "-nologo",
            "-v:quiet",
            "-t:ResolveReferences",
            "-getItem:Analyzer",
        ];

        ProcessStartInfo startInfo = new(dotnetPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        CatalogDotnetEnvironment.Apply(startInfo, dotnetPath);
        return startInfo;
    }

    // Internal: the busy-file rows start it with a fake dotnet.
    internal static async Task<IReadOnlyList<string>> RunMsbuildForAnalyzersAsync(
        string dotnetPath, string probeProjectPath, CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = CreateMsbuildStartInfo(dotnetPath, probeProjectPath);

        // The shared busy-file retry (#1222), as for the version read.
        using Process process = await ProcessStartRetry.StartAsync(startInfo, ProcessStartRetry.SystemStart, TimeProvider.System, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Failed to start `dotnet msbuild` for the probe project.");

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ProcessCleanup.KillTree(process);
            throw;
        }

        string output = await stdoutTask.ConfigureAwait(false);
        string error = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode is not 0)
        {
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"`dotnet msbuild` on the probe project failed (exit {process.ExitCode}).")
                + Environment.NewLine + "--- stdout ---" + Environment.NewLine + output + Environment.NewLine
                + "--- stderr ---" + Environment.NewLine + error);
        }

        return ParseAnalyzerPaths(output);
    }

    private static IReadOnlyList<string> ParseAnalyzerPaths(string json)
    {
        // A probe that yields no analyzers is a degraded build, not a clean run.
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement items = document.RootElement.GetProperty("Items");
        List<string> result = [];
        if (items.TryGetProperty("Analyzer", out JsonElement analyzers))
        {
            foreach (JsonElement entry in analyzers.EnumerateArray())
            {
                string? fullPath = entry.GetProperty("FullPath").GetString();
                if (string.IsNullOrEmpty(fullPath))
                {
                    continue;
                }

                if (IsVisualBasic(fullPath))
                {
                    continue;
                }

                if (IsSatellite(fullPath))
                {
                    continue;
                }

                if (IsRuntimePackSourceGenerator(fullPath))
                {
                    continue;
                }

                result.Add(fullPath);
            }
        }
        if (result.Count is 0)
        {
            throw new InvalidOperationException("Probe resolved no analyzer assemblies.");
        }
        return result;
    }

    private static bool IsRuntimePackSourceGenerator(string path)
        => path.Contains("/packs/Microsoft.NETCore.App.Ref/", StringComparison.Ordinal);

    private static bool IsVisualBasic(string path)
    {
        string name = Path.GetFileName(path);
        return name.Contains(".VisualBasic.", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("VBCSCompiler", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSatellite(string path)
    {
        string name = Path.GetFileName(path);
        return name.Contains(".resources.", StringComparison.OrdinalIgnoreCase);
    }
}