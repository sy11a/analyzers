using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// <c>@dotnet-core</c> and <c>@dotnet-host</c>: read from the analyzer assembly's embedded resources, and every ID in them
/// resolved against the reference assemblies of the running SDK, so a typo fails here and not in a consumer.
/// </summary>
public sealed class PackagedSetTests
{
    private static readonly Lazy<CSharpCompilation> _framework = new(() => CreateFrameworkCompilation());

    public static IEnumerable<TheoryDataRow<string, string>> AllIds()
    {
        foreach (string name in new[] { ManifestParser.CorePackagedSet, ManifestParser.HostPackagedSet })
        {
            Assert.True(ManifestParser.TryGetPackagedSet(name, out ManifestSet? set));
            foreach (string id in set!.Allow.Select(e => e.Id).Concat(set.Deny))
            {
                yield return new TheoryDataRow<string, string>(name, id) { TestDisplayName = $"{name}: {id}" };
            }
        }
    }

    // The ref pack of the installed SDK when there is one (that is what a consumer compiles against); otherwise the runtime's
    // own assemblies, which declare the same public API.
    private static CSharpCompilation CreateFrameworkCompilation()
    {
        string directory = ChooseReferenceDirectory();
        MetadataReference[] references =
        [
            .. Directory.GetFiles(directory, "*.dll")
                .Where(f => IsManaged(f))
                .Order(StringComparer.Ordinal)
                .Select(f => MetadataReference.CreateFromFile(f)),
        ];
        return CSharpCompilation.Create("Framework", [], references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static string ChooseReferenceDirectory()
    {
        string runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        string packs = Path.Combine(Path.GetFullPath(Path.Combine(runtimeDirectory, "..", "..", "..")), "packs", "Microsoft.NETCore.App.Ref");
        string major = Environment.Version.Major.ToString(CultureInfo.InvariantCulture);

        string directory = runtimeDirectory;
        if (Directory.Exists(packs))
        {
            string[] refDirectories =
            [
                .. Directory.GetDirectories(packs)
                    .Where(d => Path.GetFileName(d).StartsWith(major + ".", StringComparison.Ordinal))
                    .Order(StringComparer.Ordinal)
                    .Select(d => Path.Combine(d, "ref", "net" + major + ".0"))
                    .Where(d => Directory.Exists(d)),
            ];
            directory = refDirectories.Length > 0 ? refDirectories[^1] : runtimeDirectory;
        }

        return directory;
    }

    private static bool IsManaged(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            using System.Reflection.PortableExecutable.PEReader reader = new(stream);
            return reader.HasMetadata;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    private static ManifestSet Set(string name)
    {
        Assert.True(ManifestParser.TryGetPackagedSet(name, out ManifestSet? set), $"'{name}' should resolve");
        return Assert.IsType<ManifestSet>(set);
    }

    [Fact]
    public void BothSetFiles_AreEmbeddedInTheAnalyzerAssembly()
    {
        string[] names = typeof(ManifestParser).Assembly.GetManifestResourceNames();

        Assert.Contains("Sets/dotnet-core.yaml", names, StringComparer.Ordinal);
        Assert.Contains("Sets/dotnet-host.yaml", names, StringComparer.Ordinal);
    }

    [Fact]
    public void AnUnknownSet_DoesNotResolve()
    {
        Assert.False(ManifestParser.TryGetPackagedSet("dotnet-nope", out ManifestSet? set));
        Assert.Null(set);
    }

    [Fact]
    public void DotnetCore_AllowsTheEighteenPureNamespaces()
    {
        ManifestSet core = Set("dotnet-core");

        Assert.Equal("dotnet-core", core.Name, StringComparer.Ordinal);
        Assert.Equal(18, core.Allow.Length);
        string[] ids = [.. core.Allow.Select(e => e.Id)];
        Assert.All(ids, id => Assert.False(id.EndsWith(".*", StringComparison.Ordinal), $"'{id}' must be exact"));
        Assert.Contains("N:System", ids, StringComparer.Ordinal);
        Assert.Contains("N:System.Threading.Tasks", ids, StringComparer.Ordinal);
        Assert.Contains("N:System.Collections.Frozen", ids, StringComparer.Ordinal);
        Assert.DoesNotContain("N:System.IO", ids, StringComparer.Ordinal);
        Assert.All(core.Allow, e => Assert.NotNull(e.Pattern));
        Assert.Equal("System.Threading.Tasks", core.Allow.Single(e => e.Id is "N:System.Threading.Tasks").Pattern!.Pattern, StringComparer.Ordinal);
    }

    [Fact]
    public void DotnetCore_DeniesTheNondeterministicApis()
    {
        ManifestSet core = Set("dotnet-core");

        Assert.Equal(16, core.Deny.Length);
        Assert.Contains("P:System.DateTime.UtcNow", core.Deny, StringComparer.Ordinal);
        Assert.Contains("T:System.Environment", core.Deny, StringComparer.Ordinal);
        Assert.Contains("M:System.Guid.NewGuid", core.Deny, StringComparer.Ordinal);
        Assert.Contains("M:System.Type.GetType(System.String,System.Boolean,System.Boolean)", core.Deny, StringComparer.Ordinal);
        Assert.Contains("T:System.Threading.Timer", core.Deny, StringComparer.Ordinal);
    }

    [Fact]
    public void DotnetHost_IsCorePlusTheHostSubtreesWithNoDeny()
    {
        ManifestSet core = Set("dotnet-core");
        ManifestSet host = Set("dotnet-host");

        Assert.Equal("dotnet-host", host.Name, StringComparer.Ordinal);
        Assert.Empty(host.Deny);
        Assert.Equal<string>(core.Allow.Select(e => e.Id), host.Allow.Take(core.Allow.Length).Select(e => e.Id), StringComparer.Ordinal);
        Assert.Equal<string>(
            [
                "N:System.IO.*",
                "N:System.Net.*",
                "N:System.Diagnostics.*",
                "N:System.Reflection.*",
                "N:System.Runtime.InteropServices.*",
                "N:System.Security.Cryptography.*",
                "N:System.Text.Json.*",
                "N:System.Data.*",
            ],
            host.Allow.Skip(core.Allow.Length).Select(e => e.Id),
            StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AllIds))]
    public void EveryId_ResolvesInTheFrameworkReferences(string set, string id)
    {
        string lookup = id.StartsWith("N:", StringComparison.Ordinal) && id.EndsWith(".*", StringComparison.Ordinal)
            ? id[..^2]
            : id;

        ImmutableArray<ISymbol> symbols = DocumentationCommentId.GetSymbolsForDeclarationId(lookup, _framework.Value);

        Assert.False(symbols.IsDefaultOrEmpty, $"'{id}' of '{set}' (looked up as '{lookup}') resolves to nothing in the framework references");
    }
}
