using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// A temporary profile run on disk: a repository directory, a run directory (the "tempRoot"), a workspace directory and
/// packages laid out under <c>&lt;tempRoot&gt;/policy/&lt;id&gt;/&lt;version&gt;/</c> the way <c>InjectPackages</c> leaves them.
/// </summary>
internal sealed class InjectLayout : IDisposable
{
    public const string Sy11aId = "sy11a.analyzers";

    public const string Sy11aVersion = "1.2.3";

    private readonly List<ResolvedPackage> _packages = [];

    /// <summary>
    /// A layout below a temp directory whose name starts with <paramref name="namePrefix"/>.
    /// </summary>
    public InjectLayout(string namePrefix = "sy11a-inject-")
    {
        Base = Directory.CreateTempSubdirectory(namePrefix).FullName;
        Repository = Directory.CreateDirectory(Path.Combine(Base, "repo")).FullName;
        TempRoot = Directory.CreateDirectory(Path.Combine(Base, "run")).FullName;
        Workspace = Directory.CreateDirectory(Path.Combine(Base, "ws")).FullName;
    }

    public string Base { get; }

    public string Repository { get; }

    public string TempRoot { get; }

    public string Workspace { get; }

    public string PolicyRoot => Path.Combine(TempRoot, "policy");

    public IReadOnlyList<ResolvedPackage> Packages => _packages;

    public PolicyResolution Resolution => new(_packages, []);

    public void Dispose() => Directory.Delete(Base, recursive: true);

    /// <summary>
    /// Writes the package's files (each with content of its own) below <c>&lt;root&gt;/&lt;id&gt;/&lt;version&gt;</c> without
    /// adding the package to the run.
    /// </summary>
    public static ResolvedPackage Lay(string root, string id, string version, string[] analyzers, string[] buildTransitive)
    {
        string directory = Path.Combine(root, id, version);
        string[] dlls = [.. analyzers.Select(relative => WriteFile(Path.Combine(directory, relative), "dll " + relative))];
        string[] files = [.. buildTransitive.Select(relative => WriteFile(Path.Combine(directory, relative), "file " + relative))];
        return new ResolvedPackage(new PolicyPackage(id, version), directory, files, dlls);
    }

    /// <summary>
    /// Lays a package out below the run's policy root and adds it to the run.
    /// </summary>
    public ResolvedPackage AddPackage(string id, string version, string[] analyzers, string[] buildTransitive)
    {
        ResolvedPackage package = Lay(PolicyRoot, id, version, analyzers, buildTransitive);
        _packages.Add(package);
        return package;
    }

    /// <summary>
    /// The <c>sy11a.analyzers</c> package with its three <c>buildTransitive</c> entries and two analyzer dlls.
    /// </summary>
    public ResolvedPackage AddSy11aPackage() =>
        AddPackage(Sy11aId, Sy11aVersion, Sy11aAnalyzerDlls, Sy11aBuildTransitive);

    public static string[] Sy11aAnalyzerDlls { get; } =
    [
        "analyzers/dotnet/cs/Sy11a.Analyzers.Policy.dll",
        "analyzers/dotnet/cs/Sy11a.Metrics.dll",
    ];

    public static string[] Sy11aBuildTransitive { get; } =
    [
        "buildTransitive/Sy11a.Analyzers.props",
        "buildTransitive/Sy11a.Analyzers.targets",
        "buildTransitive/Sy11a.Analyzers.globalconfig",
        "buildTransitive/Sy11a.Analyzers.TestProjects.globalconfig",
    ];

    /// <summary>
    /// The trust input for the run the way <c>CheckPipeline</c> builds it: a snapshot of the verified files taken now.
    /// </summary>
    public InjectPolicy Policy(string globalConfigPath, string globalConfigHash, IReadOnlyList<ResolvedPackage>? packages = null, string? tempRoot = null)
    {
        IReadOnlyList<ResolvedPackage> list = packages ?? _packages;
        (IReadOnlyDictionary<string, string> files, IReadOnlySet<string> analyzers, IReadOnlySet<string> buildTransitive) = InjectPolicy.Snapshot(list);
        return new InjectPolicy(
            list,
            globalConfigPath,
            globalConfigHash,
            tempRoot ?? TempRoot,
            ProfileRuleOwnership.ArchOwnedIds,
            files,
            analyzers,
            buildTransitive);
    }

    /// <summary>
    /// Trust roots that are valid and point at directories of their own, outside the repository and the run.
    /// </summary>
    public TrustRoots Trust()
    {
        string packages = Directory.CreateDirectory(Path.Combine(Base, "packages")).FullName;
        string dotnet = Directory.CreateDirectory(Path.Combine(Base, "dotnet")).FullName;
        return new TrustRoots(packages, dotnet, "10.0.0", Repository);
    }

    /// <summary>
    /// A project record that names the package directory and the version the build recorded.
    /// </summary>
    public static CompiledProject Project(string packageDirectory, string? recordedVersion)
    {
        Dictionary<string, string> properties = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Sy11aAnalyzersPackageDir"] = packageDirectory,
        };
        if (recordedVersion is not null)
        {
            properties["Sy11aAnalyzersVersion"] = recordedVersion;
        }

        return new CompiledProject("App", "net10.0", Path.Combine(Path.GetTempPath(), "unused.sarif")) { Properties = properties };
    }

    private static string WriteFile(string path, string content)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }
}
