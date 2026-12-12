using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The three dlls the SYA architecture analyzer ships in the package (0003 T08: Sy11a.Analyzers.Architecture,
/// Sy11a.Metrics, YamlDotNet) are trusted by exact name, and only from the package's own analyzers folder at the
/// lockstep version. A same-named dll anywhere else is an untrusted analyzer: next to a suppressed rule it refuses the
/// suppressor's exemption, the way every other foreign analyzer does.
/// </summary>
public sealed class ArchitectureDllTrustTests : IDisposable
{
    private const string ArchitectureDll = "Sy11a.Analyzers.Architecture.dll";
    private const string MetricsDll = "Sy11a.Metrics.dll";
    private const string YamlDotNetDll = "YamlDotNet.dll";

    private const string InTreeYamlDotNet = "src/Sy11a.Analyzers.Architecture/bin/Debug/netstandard2.0/" + YamlDotNetDll;

    private const string Suppression = "CA1515 is suppressed by DiagnosticSuppressor SYS0001";

    private static readonly string[] _architectureDlls = [ArchitectureDll, MetricsDll, YamlDotNetDll];

    private static string UntrustedAnalyzer(string rendered) => $"{Suppression}; exemption refused: the project loads an untrusted analyzer <{rendered}>";

    private readonly TestRepo _repo = new()
    {
        Catalog = TestRepo.CatalogOf(("CA1515", "error")),
    };

    public void Dispose() => _repo.Dispose();

    // The message of the one SY-SUPPRESS finding for a CA1515 that SYS0001 suppresses, or null when the suppression
    // was accepted. The analyzers are the healthy record minus the dll under test, plus `extra`.
    private string? RefusalMessage(string dll, string? extra)
    {
        List<string> analyzers = [.. _repo.HealthyAnalyzers().Where(a => !a.EndsWith("/" + dll, StringComparison.Ordinal))];
        if (extra is not null)
        {
            analyzers.Add(extra);
        }

        _repo.AddSuppressed("CA1515", analyzers, DiagSuppression.Suppressor("SYS0001"));
        return _repo.BuildSuppressRefusal();
    }

    // The three dlls of the architecture analyzer, one row each.
    public static TheoryData<string> ArchitectureDlls => [.. _architectureDlls];

    [Theory]
    [MemberData(nameof(ArchitectureDlls))]
    public void AtThePackageFolder_IsTrusted(string dll)
    {
        string trusted = Path.Combine(_repo.PackagesRoot, "sy11a.analyzers", AuditedSdk.PackageVersion, "analyzers", "dotnet", "cs", dll);

        Assert.Null(RefusalMessage(dll, trusted));
    }

    // The trust packages root is spelled through a link cycle, and so is the dll: both are the same spelling, but neither
    // can be resolved, so the dll is not at the package's own folder.
    [Fact]
    public void AtThePackageFolder_WhenThePackagesRootIsALinkCycle_IsAnUntrustedAnalyzer()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        _ = LinkCycle.In(_repo.Outside);
        string cyclicRoot = Path.Combine(_repo.Outside, "a", "packages");
        _repo.Trust = new TrustRoots(cyclicRoot, _repo.NetCoreRoot, AuditedSdk.Version, _repo.Root);
        string spelled = Path.Combine(cyclicRoot, "sy11a.analyzers", AuditedSdk.PackageVersion, "analyzers", "dotnet", "cs", ArchitectureDll);

        string? message = RefusalMessage(ArchitectureDll, spelled);

        Assert.NotNull(message);
        Assert.StartsWith(Suppression + "; exemption refused", message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> OtherPackageFolders()
    {
        TheoryData<string, string> data = [];
        foreach (string dll in _architectureDlls)
        {
            data.Add(dll, "sy11a.analyzers/0.0.1/analyzers/dotnet/cs/" + dll);
            data.Add(dll, "sy11a.analyzers/PACKAGE_VERSION/analyzers/dotnet/cs/sub/" + dll);
            data.Add(dll, "sy11a.analyzers/PACKAGE_VERSION/analyzers/dotnet/roslyn4.7/cs/" + dll);
            data.Add(dll, "sy11a.analyzers/PACKAGE_VERSION/analyzers/dotnet/vb/" + dll);
            data.Add(dll, "sy11a.analyzers/PACKAGE_VERSION/lib/netstandard2.0/" + dll);
            data.Add(dll, "sy11a.analyzers/PACKAGE_VERSION/" + dll);
            data.Add(dll, "evil.package/PACKAGE_VERSION/analyzers/dotnet/cs/" + dll);
        }

        // A YamlDotNet package folder of the NuGet cache is not the package's own: only the copy packed into Sy11a.Analyzers counts.
        // The version is not the pinned one on purpose (SYT0010 flags an id/version literal that spells a pin, #1119).
        data.Add(YamlDotNetDll, "yamldotnet/0.0.1/lib/netstandard2.0/" + YamlDotNetDll);
        return data;
    }

    // #867: the Analyzers item specs keep their `.`/`..` segments at intake, so a dll spelled through the trusted folder is not the trusted dll.
    [Theory]
    [MemberData(nameof(ArchitectureDlls))]
    public void AtThePackageFolderSpelledWithDotDot_IsAnUntrustedAnalyzer(string dll)
    {
        string spelled = Path.Combine(_repo.PackagesRoot, "sy11a.analyzers", AuditedSdk.PackageVersion, "analyzers", "dotnet", "cs", "..", "cs", dll);

        string? message = RefusalMessage(dll, spelled);

        Assert.NotNull(message);
        Assert.StartsWith(Suppression + "; exemption refused", message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(OtherPackageFolders))]
    public void FromAnotherFolderOfThePackagesRoot_IsAnUntrustedAnalyzer(string dll, string relative)
    {
        string resolved = relative.Replace("PACKAGE_VERSION", AuditedSdk.PackageVersion, StringComparison.Ordinal);

        string? message = RefusalMessage(dll, Path.Combine(_repo.PackagesRoot, resolved));

        Assert.Equal(UntrustedAnalyzer("/" + resolved), message);
    }

    [Theory]
    [MemberData(nameof(ArchitectureDlls))]
    public void FromTheRepository_IsAnUntrustedAnalyzer(string dll)
    {
        string path = _repo.FullPath("tools/" + dll);

        Assert.Equal(UntrustedAnalyzer(path), RefusalMessage(dll, path));
    }

    [Theory]
    [MemberData(nameof(ArchitectureDlls))]
    public void FromOutsideThePackagesRoot_IsAnUntrustedAnalyzer(string dll)
    {
        string path = _repo.OutsidePath(dll);

        Assert.Equal(UntrustedAnalyzer(path), RefusalMessage(dll, path));
    }

    // The version Directory.Packages.props pins YamlDotNet to: `<PackageVersion Include="YamlDotNet" Version="[x.y.z]" />`.
    private static string PinnedYamlDotNetVersion()
    {
        const string prefix = "Include=\"YamlDotNet\" Version=\"[";
        string line = File.ReadLines(Path.Combine(ToolHarness.FindRepositoryRoot(), "Directory.Packages.props"))
            .Single(l => l.Contains(prefix, StringComparison.Ordinal));
        int start = line.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length;
        return line[start..line.IndexOf(']', start, StringComparison.Ordinal)];
    }

    // The real YamlDotNet.dll of the pinned version in the NuGet packages root the build restores into.
    private static string PinnedYamlDotNetDll()
    {
        string root = Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        return Path.Combine(root, "yamldotnet", PinnedYamlDotNetVersion(), "lib", "netstandard2.0", YamlDotNetDll);
    }

    // Copies `source` to `relative` under the repository and returns the full path of the copy.
    private string CopyInto(string relative, string source)
    {
        string full = _repo.FullPath(relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.Copy(source, full, overwrite: true);
        return full;
    }

    // With --self-policy unless told otherwise: the dll refused or accepted (null) for the given path.
    private string? YamlDotNetRefusal(string path, bool selfPolicy = true)
    {
        _repo.SelfPolicy = selfPolicy;
        return RefusalMessage(YamlDotNetDll, path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThePinnedYamlDotNetCacheCopy_IsAnUntrustedAnalyzerWithOrWithoutSelfPolicy(bool selfPolicy)
    {
        string pin = PinnedYamlDotNetVersion();
        string path = Path.Combine(_repo.PackagesRoot, "yamldotnet", pin, "lib", "netstandard2.0", YamlDotNetDll);

        string? message = YamlDotNetRefusal(path, selfPolicy);

        Assert.Equal(UntrustedAnalyzer($"/yamldotnet/{pin}/lib/netstandard2.0/{YamlDotNetDll}"), message);
    }

    [Fact]
    public void WithSelfPolicy_TheRealPinnedYamlDotNetInTheArchitectureBuildOutput_IsTrusted()
    {
        string path = CopyInto(InTreeYamlDotNet, PinnedYamlDotNetDll());

        Assert.Null(YamlDotNetRefusal(path));
    }

    [Fact]
    public void WithSelfPolicy_AnotherAssemblyRenamedYamlDotNetInTheArchitectureBuildOutput_IsAnUntrustedAnalyzer()
    {
        string path = CopyInto(InTreeYamlDotNet, typeof(Assert).Assembly.Location);

        Assert.Equal(UntrustedAnalyzer(path), YamlDotNetRefusal(path));
    }

    [Fact]
    public void WithSelfPolicy_ANonPeYamlDotNetInTheArchitectureBuildOutput_IsAnUntrustedAnalyzer()
    {
        string path = _repo.WriteSource(InTreeYamlDotNet, "x");

        Assert.Equal(UntrustedAnalyzer(path), YamlDotNetRefusal(path));
    }

    [Fact]
    public async Task WithSelfPolicy_ATrackedPinnedYamlDotNetInTheArchitectureBuildOutput_IsAnUntrustedAnalyzerAsync()
    {
        string path = CopyInto(InTreeYamlDotNet, PinnedYamlDotNetDll());
        await _repo.TrackAsync(path);

        Assert.Equal(UntrustedAnalyzer(path), YamlDotNetRefusal(path));
    }

    [Fact]
    public void WithoutSelfPolicy_ThePinnedYamlDotNetInTheArchitectureBuildOutput_IsAnUntrustedAnalyzer()
    {
        string path = CopyInto(InTreeYamlDotNet, PinnedYamlDotNetDll());

        Assert.Equal(UntrustedAnalyzer(path), YamlDotNetRefusal(path, selfPolicy: false));
    }

    [Theory]
    [InlineData("src/Sy11a.Metrics/bin/Debug/netstandard2.0/" + YamlDotNetDll)]
    [InlineData("src/Sy11a.Analyzers.Policy/bin/Debug/netstandard2.0/" + YamlDotNetDll)]
    [InlineData("src/Sy11a.Analyzers.Architecture/" + YamlDotNetDll)]
    [InlineData("src/Sy11a.Analyzers.Architecture/tools/" + YamlDotNetDll)]
    public void WithSelfPolicy_ThePinnedYamlDotNetUnderAnotherProjectOrOutsideBinObj_IsAnUntrustedAnalyzer(string relative)
    {
        string path = CopyInto(relative, PinnedYamlDotNetDll());

        Assert.Equal(UntrustedAnalyzer(path), YamlDotNetRefusal(path));
    }

    public static TheoryData<bool, string, bool, bool> InTreeCases()
    {
        return new()
        {
            // With --self-policy, the untracked build output of the exact in-tree project counts.
            { true, "src/Sy11a.Analyzers.Architecture/bin/Debug/netstandard2.0/" + ArchitectureDll, false, false },
            { true, "src/Sy11a.Analyzers.Architecture/obj/Debug/netstandard2.0/" + ArchitectureDll, false, false },
            { true, "src/Sy11a.Metrics/bin/Debug/netstandard2.0/" + MetricsDll, false, false },
            { true, "src/Sy11a.Analyzers.Architecture/bin/Debug/netstandard2.0/" + MetricsDll, false, false },
            { true, "src/Sy11a.Analyzers.Policy/bin/Debug/netstandard2.0/" + MetricsDll, false, false },
            { true, "src/Sy11a.Analyzers.Policy/obj/Debug/netstandard2.0/" + MetricsDll, false, false },
            // Without it, tracked, outside bin/obj, or under another project, it does not.
            { false, "src/Sy11a.Analyzers.Architecture/bin/Debug/netstandard2.0/" + ArchitectureDll, false, true },
            { true, "src/Sy11a.Analyzers.Architecture/bin/Debug/netstandard2.0/" + ArchitectureDll, true, true },
            { true, "src/Sy11a.Analyzers.Architecture/bin/Debug/netstandard2.0/" + MetricsDll, true, true },
            { true, "src/Sy11a.Analyzers.Architecture/" + ArchitectureDll, false, true },
            { true, "src/Sy11a.Metrics/bin/Debug/netstandard2.0/" + ArchitectureDll, false, true },
            { false, "src/Sy11a.Analyzers.Architecture/bin/Debug/netstandard2.0/" + MetricsDll, false, true },
            { false, "src/Sy11a.Metrics/bin/Debug/netstandard2.0/" + MetricsDll, false, true },
            { true, "src/Other/bin/Debug/netstandard2.0/" + MetricsDll, false, true },
            { false, "src/Sy11a.Analyzers.Policy/bin/Debug/netstandard2.0/" + MetricsDll, false, true },
            { true, "src/Sy11a.Analyzers.Policy/bin/Debug/netstandard2.0/" + MetricsDll, true, true },
            { true, "src/Sy11a.Analyzers.Policy/bin/Debug/netstandard2.0/" + ArchitectureDll, false, true },
            // #1245: a project folder whose name only starts with the policy project's, and the policy project's folder
            // outside bin/obj.
            { true, "src/Sy11a.Analyzers.PolicyX/bin/Debug/netstandard2.0/" + MetricsDll, false, true },
            { true, "src/Sy11a.Analyzers.Policy/" + MetricsDll, false, true },
        };
    }

    [Theory]
    [MemberData(nameof(InTreeCases))]
    public async Task FromTheInTreeProject_PassesOnlyWithSelfPolicyAndAnUntrackedBuildOutputDllAsync(
        bool selfPolicy, string relative, bool tracked, bool refused)
    {
        string dll = _repo.WriteSource(relative, "x");
        if (tracked)
        {
            await _repo.TrackAsync(dll);
        }

        _repo.SelfPolicy = selfPolicy;

        string? message = RefusalMessage(Path.GetFileName(relative), dll);

        Assert.Equal(refused ? UntrustedAnalyzer(dll) : null, message);
    }
}
