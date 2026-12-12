using System.Diagnostics;
using Sy11a.Lint.Tests;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// A fixture project copied into its own temp directory with its own NuGet config and package cache.
/// </summary>
internal sealed class Consumer : IDisposable
{
    private readonly string _root;

    private readonly IReadOnlyDictionary<string, string> _environment;

    internal Consumer(string root, string projectDirectory, string packagesPath, string httpCachePath)
    {
        _environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["NUGET_HTTP_CACHE_PATH"] = httpCachePath };
        _root = root;
        ProjectDirectory = projectDirectory;
        PackagesPath = packagesPath;
    }

    public string ProjectDirectory { get; }

    public string PackagesPath { get; }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    internal async Task<CommandResult> RunAsync(params string[] arguments)
    {
        ProcessStartInfo startInfo = PackageFixture.DotnetStartInfo(ProjectDirectory, arguments, _environment);
        string commandLine = "dotnet " + string.Join(' ', arguments);
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(
            startInfo, commandLine, PackageFixture.CommandTimeout, TestContext.Current.CancellationToken);
        return new CommandResult(exitCode, output, error, commandLine);
    }
}
