using System.IO.Compression;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// A temporary global packages folder holding the five packages of the embedded policy closure at their exact versions:
/// the four third-party ones copied from the machine's NuGet cache, Sy11a.Analyzers unpacked from the Release pack of
/// <see cref="PackedPolicy"/> (so its bytes match the embedded Release hashes). Also the run directory the resolution writes to.
/// </summary>
public sealed class PolicyRoot : IDisposable
{
    public const string PolicyId = "sy11a.analyzers";

    private static readonly string[] _configurations = ["Debug", "Release"];

    private PolicyRoot(string baseDirectory, PolicyClosure closure)
    {
        BaseDirectory = baseDirectory;
        Closure = closure;
        PackagesRoot = Path.Combine(baseDirectory, "packages");
        RunDirectory = Path.Combine(baseDirectory, "run");
        RepositoryRoot = Path.Combine(baseDirectory, "repo");
        TestDirectories.Create(PackagesRoot, RunDirectory, RepositoryRoot);
    }

    public string BaseDirectory { get; }

    public string PackagesRoot { get; }

    public string RunDirectory { get; }

    public string RepositoryRoot { get; }

    internal PolicyClosure Closure { get; }

    public string PolicyDirectory => Path.Combine(RunDirectory, "policy");

    internal TrustRoots Trust => new(PackagesRoot, Path.GetDirectoryName(RealPackages.RealDotnet())!, sdkVersion: null, RepositoryRoot);

    /// <summary>
    /// The folder of one package of the closure inside <see cref="PackagesRoot"/>.
    /// </summary>
    public string PackageDirectory(string id)
        => Path.Combine(PackagesRoot, id, Closure.Packages.Single(p => p.Id == id).Version);

    /// <summary>
    /// Builds the root. A package whose id is in <paramref name="omit"/> is left out (its restore is then needed). A missing
    /// machine prerequisite skips the test.
    /// </summary>
    public static PolicyRoot Create(PackedPolicy policy, params string[] omit)
    {
        PolicyClosure closure = LoadClosure();
        string baseDirectory = Directory.CreateTempSubdirectory("sy11a-policyroot-").FullName;
        PolicyRoot root = new(baseDirectory, closure);
        try
        {
            foreach (PolicyPackage package in closure.Packages.Where(p => !omit.Contains(p.Id, StringComparer.Ordinal)))
            {
                string target = Path.Combine(root.PackagesRoot, package.Id, package.Version);
                if (package.Id == PolicyId)
                {
                    Assert.Equal(package.Version, policy.PackageVersion, StringComparer.Ordinal);
                    ZipFile.ExtractToDirectory(Path.Combine(policy.FeedDirectory, $"Sy11a.Analyzers.{package.Version}.nupkg"), target);
                    continue;
                }

                string source = Path.Combine(RealPackages.NuGetCache(), package.Id, package.Version);
                Assert.SkipWhen(!Directory.Exists(source), $"the NuGet cache {RealPackages.NuGetCache()} holds no {package.Id} {package.Version}; the machine prerequisite is missing.");
                ToolHarness.CopyDirectory(source, target);
            }

            _ = RealPackages.RealDotnet();
            return root;
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The closure the lint embeds. When the assembly has no such resource (the defect <c>PolicyClosureTests</c> pins), the
    /// file the build target wrote to obj is read instead, so the verification tests still run and fail only for their own reasons.
    /// </summary>
    internal static PolicyClosure LoadClosure()
    {
        PolicyClosure? embedded = PolicyClosure.ReadFromAssembly(typeof(PolicyClosure).Assembly);
        if (embedded is not null)
        {
            return embedded;
        }

        string project = Path.Combine(ToolHarness.FindRepositoryRoot(), "src", "Sy11a.Lint", "obj");
        string? file = _configurations
            .Select(configuration => Path.Combine(project, configuration, "policy-closure.txt"))
            .FirstOrDefault(path => File.Exists(path));
        Assert.SkipWhen(file is null, "neither the embedded policy closure nor the file the build target writes exists.");
        // The fallback has no embedded Sy11aPackageVersion to compare with: the file's own sy11a.analyzers version stands in.
        string text = File.ReadAllText(file!);
        string[]? policyLine = text.Split('\n')
            .Select(line => line.Split(' '))
            .FirstOrDefault(parts => parts is ["package", PolicyId, _]);
        if (policyLine is null)
        {
            Assert.Fail($"{file} has no 'package {PolicyId} <version>' line.");
        }

        string version = policyLine[2].Trim();
        using StringReader reader = new(text);
        return PolicyClosure.Parse(reader, version)!;
    }

    /// <summary>
    /// Every file of the package's folder in the root whose path relative to the package starts with
    /// <paramref name="subDirectory"/>, in a stable order.
    /// </summary>
    public string[] Files(string id, string subDirectory)
    {
        string directory = Path.Combine(PackageDirectory(id), subDirectory);
        return [.. Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
    }

    public void Dispose()
    {
        // The policy copies are read-only: make them removable first.
        foreach (string file in Directory.EnumerateFiles(BaseDirectory, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        try
        {
            Directory.Delete(BaseDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
