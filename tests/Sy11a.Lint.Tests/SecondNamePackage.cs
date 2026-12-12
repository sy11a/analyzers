using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1417 (the Opus review's MAJOR): one package of a parsed policy closure written under a packages root with the bytes the
/// closure lists - an analyzer DLL and a buildTransitive file of sy11a.analyzers - so the closure check passes it as written and
/// the only thing a row changes is a second name (a hard link) on one listed file. The other four policy ids get a package line
/// and a DLL line each (the parser requires the five) and no directory, so the check skips them.
/// </summary>
internal sealed class SecondNamePackage
{
    public const string Id = "sy11a.analyzers";

    public const string Version = "1.0.0";

    public const string DllRelative = "analyzers/dotnet/cs/Sy11a.Analyzers.dll";

    public const string BuildTransitiveRelative = "buildTransitive/Sy11a.Analyzers.Generated.props";

    private const string DllBytes = "genuine analyzer";

    private const string BuildTransitiveBytes = "<Project />";

    private static readonly string[] _otherIds =
    [
        "meziantou.analyzer",
        "microsoft.visualstudio.threading.analyzers",
        "roslynator.analyzers",
        "microsoft.codeanalysis.bannedapianalyzers",
    ];

    private SecondNamePackage(PolicyClosure closure, string packageDirectory)
    {
        Closure = closure;
        PackageDirectory = packageDirectory;
        Dll = Path.Combine(packageDirectory, DllRelative.Replace('/', Path.DirectorySeparatorChar));
        BuildTransitive = Path.Combine(packageDirectory, BuildTransitiveRelative.Replace('/', Path.DirectorySeparatorChar));
    }

    public PolicyClosure Closure { get; }

    // <packages root>/sy11a.analyzers/1.0.0, the directory the refusal names.
    public string PackageDirectory { get; }

    public string Dll { get; }

    public string BuildTransitive { get; }

    // Writes the package under `packagesRoot` (created when missing) and parses the closure that lists its two files.
    public static SecondNamePackage Write(string packagesRoot)
    {
        string packageDirectory = Path.Combine(packagesRoot, Id, Version);
        SecondNamePackage package = new(Parse(), packageDirectory);
        WriteFile(package.Dll, DllBytes);
        WriteFile(package.BuildTransitive, BuildTransitiveBytes);
        File.WriteAllText(Path.Combine(packageDirectory, ".nupkg.metadata"), "{}");
        return package;
    }

    private static PolicyClosure Parse()
    {
        StringBuilder text = new();
        _ = text.Append(CultureInfo.InvariantCulture, $"package {Id} {Version}\n");
        _ = text.Append(CultureInfo.InvariantCulture, $"dll {Id} {DllRelative} {Hash(DllBytes)}\n");
        _ = text.Append(CultureInfo.InvariantCulture, $"file {Id} {BuildTransitiveRelative} {Hash(BuildTransitiveBytes)}\n");
        foreach (string id in _otherIds)
        {
            _ = text.Append(CultureInfo.InvariantCulture, $"package {id} 2.0.0\n");
            _ = text.Append(CultureInfo.InvariantCulture, $"dll {id} analyzers/dotnet/cs/{id}.dll {Hash("dll of " + id)}\n");
        }

        using StringReader reader = new(text.ToString());
        return Assert.IsType<PolicyClosure>(PolicyClosure.Parse(reader, Version));
    }

    private static void WriteFile(string path, string content)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Hash(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
