using System.Reflection;
using Sy11a.Lint.Tests;

namespace Sy11a.Arch.Tests;

/// <summary>
/// Packs one tool project into a temp feed and installs it into a temp folder, the way a consumer gets it; shared by the
/// packed-tool fixtures of the test projects (linked, never referenced).
/// The NuGet packages folder and http cache are private to the install, so the machine's global cache never holds a test build.
/// The install lives under the test output directory, off the RAM-backed temp folder.
/// </summary>
internal sealed class PackedToolInstall : IDisposable
{
    private readonly string _root;

    private PackedToolInstall(string root, string packagePath, string packageVersion, string toolDirectory, string command)
    {
        _root = root;
        PackagePath = packagePath;
        PackageVersion = packageVersion;
        ToolDirectory = toolDirectory;
        Executable = Path.Combine(toolDirectory, command);
    }

    public string PackagePath { get; }

    public string PackageVersion { get; }

    public string ToolDirectory { get; }

    public string Executable { get; }

    /// <summary>
    /// Packs <c>src/&lt;packageId&gt;</c> and installs the package; <paramref name="testAssembly"/> names the build configuration
    /// (its <c>BuildConfiguration</c> assembly metadata) the pack uses. A failed step fails the test with what the command said.
    /// </summary>
    public static async Task<PackedToolInstall> CreateAsync(string packageId, string command, Assembly testAssembly, CancellationToken cancellationToken)
    {
        string configuration = testAssembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key is "BuildConfiguration").Value!;
        // Under the test output directory, not Path.GetTempPath(): /tmp is RAM on this machine, and the pack leaves build artifacts
        // and a private NuGet packages folder (#722). The folder is removed on Dispose; a killed run leaves it in bin/, which a clean removes.
        string root = Path.Combine(AppContext.BaseDirectory, "packed-tools", command + "-" + Guid.NewGuid().ToString("N"));
        string feed = Path.Combine(root, "feed");
        string packages = Path.Combine(root, "packages");
        string toolDirectory = Path.Combine(root, "tool");
        _ = Directory.CreateDirectory(feed);
        _ = Directory.CreateDirectory(packages);
        try
        {
            // The http cache is private to the install, like the packages folder: restores of other test runs on the machine
            // never write the cache this pack and the tool install read (#399). Its two commands share it, so the install
            // reuses what the pack downloaded.
            Dictionary<string, string> environment = new(StringComparer.Ordinal)
            {
                ["NUGET_PACKAGES"] = packages,
                ["NUGET_HTTP_CACHE_PATH"] = Path.Combine(root, "http-cache"),
            };

            // The pack builds into the install's own folder: building into the repository's bin/obj would rewrite the
            // tool's dll and runtimeconfig.json that the in-process and child-process tests of the same run use.
            CommandRun pack = await CommandRunner.RunAsync(
                "dotnet",
                ["pack", Path.Combine(RepositoryRoot.Find(), "src", packageId), "-c", configuration, "-o", feed, "--artifacts-path", Path.Combine(root, "artifacts")],
                root,
                environment,
                cancellationToken);
            Assert.True(pack.ExitCode is 0, "dotnet pack failed:" + Environment.NewLine + pack.Describe());

            string packagePath = Assert.Single(Directory.GetFiles(feed, packageId + ".*.nupkg"));
            string packageVersion = Path.GetFileNameWithoutExtension(packagePath)[(packageId.Length + 1)..];

            // The tool's own dependencies come from the machine's packages (offline) or nuget.org.
            string machinePackages = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
            CommandRun install = await CommandRunner.RunAsync(
                "dotnet",
                ["tool", "install", packageId, "--version", packageVersion, "--tool-path", toolDirectory, "--add-source", feed, "--add-source", machinePackages, "--ignore-failed-sources"],
                root,
                environment,
                cancellationToken);
            Assert.True(install.ExitCode is 0, "dotnet tool install failed:" + Environment.NewLine + install.Describe());

            return new PackedToolInstall(root, packagePath, packageVersion, toolDirectory, command);
        }
        catch (Exception)
        {
            Remove(root);
            throw;
        }
    }

    public void Dispose() => Remove(_root);

    // A cleanup error never hides the failure that led here.
    private static void Remove(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
