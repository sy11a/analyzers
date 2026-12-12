using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using Xunit;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// #1368 C1: the packed Sy11a.Analyzers ships Sy11aComputeGeneratedCodeLines precompiled in buildTransitive, next to the
/// targets that load it, with its one Sy11a dependency Sy11a.Metrics.dll (the EF-migration check) beside it, and a consumer
/// build loads the task from there (not from an inline RoslynCodeTaskFactory compile).
/// </summary>
public sealed class PackagedTaskTests(PackageFixture package)
{
    private const string TasksEntry = "buildTransitive/Sy11a.Analyzers.Tasks.dll";
    private const string MetricsEntry = "buildTransitive/Sy11a.Metrics.dll";
    private const string AnalyzerMetricsEntry = "analyzers/dotnet/cs/Sy11a.Metrics.dll";

    [Fact]
    public void Nupkg_ShipsTheTaskDllAndItsMetricsDllInBuildTransitiveAndNoMsBuildOrRoslynAssembly()
    {
        using ZipArchive archive = ZipFile.OpenRead(package.PackagePath);
        string[] entries = [.. archive.Entries.Select(e => e.FullName)];

        _ = Assert.Single(entries, e => string.Equals(e, TasksEntry, StringComparison.Ordinal));
        _ = Assert.Single(entries, e => string.Equals(e, MetricsEntry, StringComparison.Ordinal));
        Assert.Contains("buildTransitive/Sy11a.Analyzers.targets", entries, StringComparer.Ordinal);
        Assert.DoesNotContain(entries, e => Path.GetFileName(e).StartsWith("Microsoft.Build", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries, e => Path.GetFileName(e).StartsWith("Microsoft.NET.StringTools", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries, e => e.StartsWith("buildTransitive/", StringComparison.Ordinal)
            && Path.GetFileName(e).StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries, e => e.StartsWith("buildTransitive/", StringComparison.Ordinal)
            && e.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(e, TasksEntry, StringComparison.Ordinal)
            && !string.Equals(e, MetricsEntry, StringComparison.Ordinal));
    }

    // The task's Sy11a.Metrics.dll is the same build output the analyzers load: one assembly, two places in the package.
    [Fact]
    public void Nupkg_BuildTransitiveMetricsDllIsByteIdenticalToTheAnalyzersMetricsDll()
    {
        using ZipArchive archive = ZipFile.OpenRead(package.PackagePath);

        byte[] nextToTheTask = ReadEntry(archive, MetricsEntry);
        byte[] analyzer = ReadEntry(archive, AnalyzerMetricsEntry);

        Assert.NotEmpty(nextToTheTask);
        Assert.Equal(analyzer, nextToTheTask);
    }

    // The task project is a build-only ProjectReference of the package (PrivateAssets="all") and the MSBuild contract is
    // compile-only: neither may surface as a package dependency a consumer would restore.
    [Fact]
    public void Nupkg_NuspecDeclaresNoDependencyOnTheTaskProjectOrMsBuild()
    {
        using ZipArchive archive = ZipFile.OpenRead(package.PackagePath);
        XDocument nuspec;
        using (Stream stream = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open())
        {
            nuspec = XDocument.Load(stream);
        }

        List<string> dependencies = [];
        foreach (XElement dependency in nuspec.Descendants().Where(e => e.Name.LocalName is "dependency"))
        {
            dependencies.Add((string?)dependency.Attribute("id") ?? string.Empty);
        }

        Assert.NotEmpty(dependencies);
        Assert.DoesNotContain(dependencies, id => id.StartsWith("Sy11a.Analyzers.Tasks", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(dependencies, id => id.StartsWith("Microsoft.Build", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(dependencies, id => id.StartsWith("Microsoft.NET.StringTools", StringComparison.OrdinalIgnoreCase));
    }

    // The MSBuild that loads the task supplies Microsoft.Build.Framework, and the EF-migration check is read from
    // Sy11a.Metrics, which ships next to the task: the dll references the contract, Sy11a.Metrics and the runtime only, no
    // other Sy11a assembly and no Roslyn assembly, and no longer compiles its own copy of EfMigrationFileName.
    [Fact]
    public void Nupkg_TaskDllReferencesTheMsBuildContractAndSy11aMetricsOnly()
    {
        using ZipArchive archive = ZipFile.OpenRead(package.PackagePath);
        using PEReader peReader = new(new MemoryStream(ReadEntry(archive, TasksEntry)));
        MetadataReader reader = peReader.GetMetadataReader();
        List<string> references = [];
        foreach (AssemblyReferenceHandle handle in reader.AssemblyReferences)
        {
            references.Add(reader.GetString(reader.GetAssemblyReference(handle).Name));
        }

        Assert.Contains("Microsoft.Build.Framework", references, StringComparer.Ordinal);
        Assert.Equal(["Sy11a.Metrics"], references.Where(r => r.StartsWith("Sy11a.", StringComparison.Ordinal)), StringComparer.Ordinal);
        Assert.DoesNotContain(references, r => r.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal));
        Assert.DoesNotContain(
            reader.TypeDefinitions.Select(handle => reader.GetTypeDefinition(handle)),
            type => string.Equals(reader.GetString(type.Name), "EfMigrationFileName", StringComparison.Ordinal));
    }

    private static byte[] ReadEntry(ZipArchive archive, string fullName)
    {
        using MemoryStream bytes = new();
        using (Stream stream = Assert.Single(archive.Entries, e => string.Equals(e.FullName, fullName, StringComparison.Ordinal)).Open())
        {
            stream.CopyTo(bytes);
        }

        return bytes.ToArray();
    }

    [Fact]
    public async Task Consumer_LoadsTheTaskFromTheBuildTransitiveDllOfThePackageAsync()
    {
        using Consumer consumer = package.CreateConsumer("Clean");

        CommandResult result = await consumer.RunAsync("build", "-v:d");

        Assert.True(result.ExitCode is 0, result.Describe());
        string dll = Path.Combine(consumer.PackagesPath, "sy11a.analyzers", package.PackageVersion, "buildTransitive", "Sy11a.Analyzers.Tasks.dll");
        // MSBuild's detailed log names the factory's assembly by its full path and the factory by its FactoryName.
        string[] expected =
        [
            $"Initializing task factory \"Sy11a.Analyzers.Tasks.GeneratedCodeLinesTaskFactory\" from assembly \"{dll}\"",
            "Using \"Sy11aComputeGeneratedCodeLines\" task from the task factory \"GeneratedCodeLinesTaskFactory\"",
        ];
        Assert.All(expected, line => Assert.Contains(line, result.Output, StringComparison.Ordinal));
        Assert.False(result.Output.Contains("RoslynCodeTaskFactory", StringComparison.Ordinal), result.Describe());
        string[] configs = Directory.GetFiles(Path.Combine(consumer.ProjectDirectory, "obj"), "*.Sy11aGeneratedCode.globalconfig", SearchOption.AllDirectories);
        string config = Assert.Single(configs);
        Assert.StartsWith("is_global = true\n[", await File.ReadAllTextAsync(config, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }
}
