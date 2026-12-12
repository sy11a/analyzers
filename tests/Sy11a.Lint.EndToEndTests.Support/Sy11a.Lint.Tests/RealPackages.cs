using System.IO.Compression;
using System.Runtime.InteropServices;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The real, signed packages in the machine's NuGet cache and the real dotnet that verifies them, plus the edits that turn a
/// copy of a package into an unsigned or tampered one. A test that needs a missing prerequisite is skipped.
/// </summary>
public static class RealPackages
{
    public const string MicrosoftIds = "microsoft.entityframeworkcore.analyzers,microsoft.extensions.logging.abstractions,microsoft.extensions.options,microsoft.extensions.dependencyinjection.abstractions";

    public static string NuGetCache()
    {
        string? configured = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        return string.IsNullOrEmpty(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages")
            : configured;
    }

    // analyzers/dotnet/cs/<x>.dll or analyzers/dotnet/<roslynX.Y>/cs/<x>.dll, no satellite assembly.
    private static bool IsAnalyzerEntry(string name)
    {
        string[] parts = name.Split('/');
        bool shape = parts.Length is 4 or 5
            && parts[0] is "analyzers" && parts[1] is "dotnet" && parts[^2] is "cs"
            && (parts.Length is 4 || parts[2].StartsWith("roslyn", StringComparison.Ordinal));
        return shape
            && parts[^1].EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            && !parts[^1].EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase);
    }

    public static RealPackage? FindReal(string ids, bool requireSignature = true)
    {
        foreach (string id in ids.Split(','))
        {
            string idDirectory = Path.Combine(NuGetCache(), id);
            if (!Directory.Exists(idDirectory))
            {
                continue;
            }

            foreach (string versionDirectory in Directory.EnumerateDirectories(idDirectory).Order(StringComparer.Ordinal))
            {
                string version = Path.GetFileName(versionDirectory);
                string nupkg = Path.Combine(versionDirectory, $"{id}.{version}.nupkg");
                if (!File.Exists(nupkg))
                {
                    continue;
                }

                using ZipArchive zip = ZipFile.OpenRead(nupkg);
                string? entry = zip.Entries.Select(e => e.FullName).Where(e => IsAnalyzerEntry(e)).Order(StringComparer.Ordinal).FirstOrDefault();
                if (entry is not null && (!requireSignature || zip.GetEntry(".signature.p7s") is not null))
                {
                    return new RealPackage(id, version, nupkg, entry);
                }
            }
        }

        return null;
    }

    public static RealPackage RequireReal(string ids, string what)
    {
        RealPackage? package = FindReal(ids);
        Assert.SkipWhen(package is null, $"the NuGet cache {NuGetCache()} holds no signed {what} package ({ids}); the machine prerequisite is missing.");
        return package;
    }

    // The .NET install running the tests: the lint verifies packages with the trusted dotnet of that install.
    public static string RealDotnet()
    {
        string runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory().TrimEnd('/');
        string[] segments = runtimeDirectory.Split('/');
        int shared = Array.LastIndexOf(segments, "shared");
        string dotnet = shared < 0 ? string.Empty : Path.Combine(string.Join('/', segments, 0, shared), "dotnet");
        Assert.SkipWhen(!File.Exists(dotnet), "no dotnet next to the running .NET runtime; the machine prerequisite is missing.");
        return dotnet;
    }

    // The bytes of the package's .signature.p7s entry.
    public static async Task<byte[]> ReadSignatureAsync(RealPackage package)
    {
        await using ZipArchive zip = await ZipFile.OpenReadAsync(package.Nupkg, TestContext.Current.CancellationToken);
        await using Stream entry = await zip.GetEntry(".signature.p7s")!.OpenAsync(TestContext.Current.CancellationToken);
        await using MemoryStream buffer = new();
        await entry.CopyToAsync(buffer, TestContext.Current.CancellationToken);
        return buffer.ToArray();
    }

    // Extracts the package's analyzer dll entry to dll, as NuGet restore does.
    public static async Task ExtractAnalyzerAsync(RealPackage package, string dll)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
        await using ZipArchive zip = await ZipFile.OpenReadAsync(package.Nupkg, TestContext.Current.CancellationToken);
        await using Stream source = await zip.GetEntry(package.EntryPath)!.OpenAsync(TestContext.Current.CancellationToken);
        await using FileStream target = File.Create(dll);
        await source.CopyToAsync(target, TestContext.Current.CancellationToken);
    }

    // #1333: plants the real nupkg of `id` `sourceVersion` from the machine cache, and its analyzer dll, under the `version`
    // folder and file names of `packages`. `closure` trusts other versions of `id`, but neither `id` `version` nor a closure
    // package of `id`, so only the version keeps the planted folder out of the trusted closure.
    internal static async Task<(string Nupkg, string Dll)> PlantUntrustedVersionAsync(
        string packages, PolicyClosure closure, string id, string sourceVersion, string version, string entry)
    {
        string source = Path.Combine(NuGetCache(), id, sourceVersion, $"{id}.{sourceVersion}.nupkg");
        Assert.SkipWhen(!File.Exists(source), $"the NuGet cache {NuGetCache()} holds no {id} {sourceVersion}; the machine prerequisite is missing.");
        Assert.Contains(closure.TrustedPackages, p => p.Id == id);
        Assert.DoesNotContain(closure.TrustedPackages, p => p.Id == id && p.Version == version);
        Assert.DoesNotContain(closure.Packages, p => p.Id == id);
        string folder = Directory.CreateDirectory(Path.Combine(packages, id, version)).FullName;
        string nupkg = Path.Combine(folder, $"{id}.{version}.nupkg");
        File.Copy(source, nupkg);
        string dll = Path.Combine(folder, entry);
        await ExtractAnalyzerAsync(new RealPackage(id, sourceVersion, source, entry), dll);
        return (nupkg, dll);
    }

    public static void RemoveEntry(string nupkg, string entryName)
    {
        using FileStream stream = new(nupkg, FileMode.Open, FileAccess.ReadWrite);
        using ZipArchive zip = new(stream, ZipArchiveMode.Update);
        zip.GetEntry(entryName)!.Delete();
    }

    internal static async Task ReplaceEntryAsync(string nupkg, string entryName, byte[] content)
    {
        await using FileStream stream = new(nupkg, FileMode.Open, FileAccess.ReadWrite);
        await using ZipArchive zip = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Update, leaveOpen: false, entryNameEncoding: null, TestContext.Current.CancellationToken);
        zip.GetEntry(entryName)!.Delete();
        await using Stream entry = await zip.CreateEntry(entryName).OpenAsync(TestContext.Current.CancellationToken);
        await entry.WriteAsync(content, TestContext.Current.CancellationToken);
    }

    // A nupkg whose only entry is a .signature.p7s with the given bytes.
    internal static async Task WriteSignatureOnlyAsync(string nupkg, byte[] signature)
    {
        await using FileStream stream = new(nupkg, FileMode.Create, FileAccess.ReadWrite);
        await using ZipArchive zip = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: null, TestContext.Current.CancellationToken);
        await using Stream entry = await zip.CreateEntry(".signature.p7s").OpenAsync(TestContext.Current.CancellationToken);
        await entry.WriteAsync(signature, TestContext.Current.CancellationToken);
    }

    public static async Task TamperAsync(string dll)
    {
        byte[] bytes = await File.ReadAllBytesAsync(dll, TestContext.Current.CancellationToken);
        bytes[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(dll, bytes, TestContext.Current.CancellationToken);
    }
}
