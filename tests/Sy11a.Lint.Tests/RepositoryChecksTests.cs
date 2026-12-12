using System.Globalization;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The repository-level checks: SY-NOPOLICY, SY-POLICYVERSION, SY-VERSIONOVERRIDE, SY-SDKPIN and the lint-side SY-SDK.
/// </summary>
public sealed class RepositoryChecksTests : IDisposable
{
    private const string Suffix = "; pin the SDK the policy was audited against with rollForward latestPatch";

    // The audited SDK's feature band (`11.0.1` for 11.0.100) and another patch of it (`11.0.199`): the fixtures follow the
    // SDK the lint was built against instead of spelling one.
    private static string AuditedBand
    {
        get
        {
            Version audited = Version.Parse(AuditedSdk.Version);
            return string.Create(CultureInfo.InvariantCulture, $"{audited.Major}.{audited.Minor}.{audited.Build / 100}");
        }
    }

    private static string AuditedBandOtherPatch
    {
        get
        {
            Version audited = Version.Parse(AuditedSdk.Version);
            return string.Create(CultureInfo.InvariantCulture, $"{audited.Major}.{audited.Minor}.{(audited.Build / 100 * 100) + 99}");
        }
    }

    private static readonly string[] _architectureDlls = ["Sy11a.Analyzers.Architecture.dll", "Sy11a.Metrics.dll", "YamlDotNet.dll"];

    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private string ProjectFile(string name = "App", string directory = "src/App") => _repo.FullPath($"{directory}/{name}.csproj");

    private CompiledProject AddApp(string name = "App", string directory = "src/App", Func<CompiledProject, CompiledProject>? configure = null)
    {
        return _repo.AddScanned(name, "net10.0", p =>
        {
            CompiledProject withPath = p with { ProjectPath = ProjectFile(name, directory) };
            return configure is null ? withPath : configure(withPath);
        });
    }

    private void WriteGlobalJson(string text, string directory = "")
    {
        string path = _repo.FullPath(Path.Combine(directory, "global.json"));
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // The per-project band check runs when the lint-side `dotnet --version` is unknown or agrees with the build.
    private void ForgetTheLintSideSdk() =>
        _repo.Trust = new TrustRoots(_repo.PackagesRoot, _repo.NetCoreRoot, sdkVersion: null, _repo.Root);

    private IReadOnlyList<Finding> Of(string ruleId) => [.. _repo.Build().Findings.Where(f => string.Equals(f.RuleId, ruleId, StringComparison.Ordinal))];

    // A build that records no package; only the audited SDK so SY-SDK stays quiet.
    private static Dictionary<string, string> BareProperties() =>
        new(StringComparer.OrdinalIgnoreCase) { ["Sy11aSdkDirVersion"] = AuditedSdk.Version };

    private static Dictionary<string, string> With(CompiledProject project, string name, string value) =>
        With(project.Properties, name, value);

    private static Dictionary<string, string> With(IReadOnlyDictionary<string, string> properties, string name, string value)
    {
        Dictionary<string, string> copy = new(properties, StringComparer.OrdinalIgnoreCase)
        {
            [name] = value,
        };
        return copy;
    }

    private static Dictionary<string, string> Without(CompiledProject project, params string[] names)
    {
        Dictionary<string, string> properties = new(project.Properties, StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            _ = properties.Remove(name);
        }

        return properties;
    }

    // ---- SY-NOPOLICY: the project gets no policy ----

    [Fact]
    public async Task ProjectWithTrackedCompileFilesAndNoPackage_IsNoPolicyAtItsProjectFileAsync()
    {
        string source = _repo.WriteSource("src/App/A.cs", "class A { }");
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            ProjectPath = ProjectFile(),
            Properties = BareProperties(),
            CompileFiles = [source],
        });
        await _repo.TrackAsync(source);

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-NOPOLICY", finding.RuleId);
        Assert.Equal("App does not get the Sy11a.Analyzers policy", finding.Message);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    // #867: SY-NOPOLICY shares PackageDirConfigNote with SY-BUILDPROP, so a main config kept raw through a `..` spelling is named there too.
    [Fact]
    public async Task OnUnix_NoPolicyNamesTheMainConfigSpellingThatIntakeKeptRawAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string source = _repo.WriteSource("src/App/A.cs", "class A { }");
        string spelled = $"{_repo.PackageDir}/nothere/../Sy11a.Analyzers.globalconfig";
        _ = AddApp(configure: p => p with
        {
            CompileFiles = [source],
            ConfigFiles = [_repo.MainConfigPath],
            RawConfigSpellings = new Dictionary<string, string>(StringComparer.Ordinal) { [_repo.MainConfigPath] = spelled },
        });
        await _repo.TrackAsync(source);

        Finding finding = Assert.Single(Of("SY-NOPOLICY"));

        Assert.Contains("contains a '.' or '..' segment", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProjectWhoseOnlyCompileFileIsBuildOutput_IsNotNoPolicyAsync()
    {
        string generated = _repo.WriteSource("src/App/obj/Gen.cs", "class G { }");
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            ProjectPath = ProjectFile(),
            Properties = BareProperties(),
            CompileFiles = [generated],
            IntermediateDirectories = [_repo.FullPath("src/App/obj/")],
        });
        await _repo.TrackAsync(_repo.WriteSource("README.md", "x"));

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public async Task ProjectWithAnUntrackedNotIgnoredSource_IsNoPolicyAsync()
    {
        string generated = _repo.WriteSource("src/App/obj/Gen.cs", "class G { }");
        string untracked = _repo.WriteSource("src/App/B.cs", "class B { }");
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            ProjectPath = ProjectFile(),
            Properties = BareProperties(),
            CompileFiles = [generated, untracked],
            IntermediateDirectories = [_repo.FullPath("src/App/obj/")],
        });
        // B.cs was never added to git and no ignore rule covers it: a new project must not escape the check.
        await _repo.TrackAsync(_repo.WriteSource("README.md", "x"));

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-NOPOLICY", finding.RuleId);
    }

    [Fact]
    public async Task NewUntrackedProjectWithoutThePackage_IsNoPolicyAsync()
    {
        string tracked = _repo.WriteSource("src/Old/A.cs", "class A { }");
        string untracked = _repo.WriteSource("src/New/N.cs", "class N { }");
        _ = _repo.AddBare("New", "net10.0", p => p with
        {
            ProjectPath = ProjectFile("New", "src/New"),
            Properties = BareProperties(),
            CompileFiles = [untracked],
        });
        await _repo.TrackAsync(tracked);

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-NOPOLICY", finding.RuleId);
        Assert.Equal("src/New/New.csproj:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public async Task ProjectWhoseOnlyCompileFileIsGitIgnored_IsNotNoPolicyAsync()
    {
        string ignoreFile = _repo.WriteSource(".gitignore", "Ignored.cs");
        string ignored = _repo.WriteSource("src/App/Ignored.cs", "class I { }");
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            ProjectPath = ProjectFile(),
            Properties = BareProperties(),
            CompileFiles = [ignored],
        });
        await _repo.TrackAsync(ignoreFile);

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public async Task IgnoredFileDoesNotHideAnUntrackedSiblingSourceAsync()
    {
        string ignoreFile = _repo.WriteSource(".gitignore", "Ignored.cs");
        string ignored = _repo.WriteSource("src/App/Ignored.cs", "class I { }");
        string sibling = _repo.WriteSource("src/App/Sibling.cs", "class S { }");
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            ProjectPath = ProjectFile(),
            Properties = BareProperties(),
            CompileFiles = [ignored, sibling],
        });
        await _repo.TrackAsync(ignoreFile);

        Assert.Equal("SY-NOPOLICY", Assert.Single(_repo.Build().Findings).RuleId);
    }

    [Fact]
    public async Task ProjectWhoseOnlyCompileFileIsInsideAnIgnoredDirectory_IsNotNoPolicyAsync()
    {
        string ignoreFile = _repo.WriteSource(".gitignore", "Generated/");
        string inIgnoredDirectory = _repo.WriteSource("src/App/Generated/X.cs", "class X { }");
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            ProjectPath = ProjectFile(),
            Properties = BareProperties(),
            CompileFiles = [inIgnoredDirectory],
        });
        await _repo.TrackAsync(ignoreFile);

        Assert.True(_repo.Tracked!.IsIgnored(inIgnoredDirectory));
        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public async Task ForceAddedTrackedFileMatchingAnIgnoreRule_CountsAsync()
    {
        string ignoreFile = _repo.WriteSource(".gitignore", "A.cs");
        string source = _repo.WriteSource("src/App/A.cs", "class A { }");
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            ProjectPath = ProjectFile(),
            Properties = BareProperties(),
            CompileFiles = [source],
        });
        // TrackAsync adds with -f, so A.cs is tracked although the ignore rule matches it.
        await _repo.TrackAsync(ignoreFile, source);

        Assert.False(_repo.Tracked!.IsIgnored(source));
        Assert.Equal("SY-NOPOLICY", Assert.Single(_repo.Build().Findings).RuleId);
    }

    [Fact]
    public void IsIgnored_MatchesAncestorDirectoryEntriesButNeverAboveTheRepositoryRoot()
    {
        string root = _repo.FullPath("work");
        string above = PathHelper.NormalizeAbsolute(Path.GetDirectoryName(root)!) + "/";
        string ignoredInside = PathHelper.NormalizeAbsolute(Path.Combine(root, "src", "Generated")) + "/";

        TrackedFiles inside = TrackedFiles.FromGitOutput(string.Empty, root, [with(global::System.StringComparer.Ordinal), ignoredInside]);
        Assert.True(inside.IsIgnored(Path.Combine(root, "src", "Generated", "X.cs")));
        Assert.True(inside.IsIgnored(Path.Combine(root, "src", "Generated", "deep", "Y.cs")));
        Assert.False(inside.IsIgnored(Path.Combine(root, "src", "Other", "Z.cs")));
        Assert.False(inside.IsIgnored(Path.Combine(root, "src", "GeneratedNot", "Z.cs")));

        // An entry for a directory above the repository root is never consulted.
        TrackedFiles aboveOnly = TrackedFiles.FromGitOutput(string.Empty, root, [with(global::System.StringComparer.Ordinal), above]);
        Assert.False(aboveOnly.IsIgnored(Path.Combine(root, "src", "A.cs")));
    }

    [Fact]
    public async Task LinkedCompileFileOutsideTheRepositoryRoot_CountsAsync()
    {
        string linked = _repo.OutsidePath("Linked.cs");
        await File.WriteAllTextAsync(linked, "class L { }", TestContext.Current.CancellationToken);
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            ProjectPath = ProjectFile(),
            Properties = BareProperties(),
            CompileFiles = [linked],
        });
        await _repo.TrackAsync(_repo.WriteSource("README.md", "x"));

        Assert.Equal("SY-NOPOLICY", Assert.Single(_repo.Build().Findings).RuleId);
    }

    [Fact]
    public void WithoutGit_AFileMatchingAnIgnoreRuleStillCounts()
    {
        _ = _repo.WriteSource(".gitignore", "Ignored.cs");
        string ignored = _repo.WriteSource("src/App/Ignored.cs", "class I { }");
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            ProjectPath = ProjectFile(),
            Properties = BareProperties(),
            CompileFiles = [ignored],
        });

        Assert.False(TrackedFiles.Unavailable.IsIgnored(ignored));
        Assert.Equal("SY-NOPOLICY", Assert.Single(_repo.Build().Findings).RuleId);
    }

    [Fact]
    public void ProjectWithNoCompileFilesAtAll_IsNotNoPolicy()
    {
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            ProjectPath = ProjectFile(),
            Properties = BareProperties(),
        });

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void WithoutGit_AnyCompileFileThatIsNotBuildOutputCounts()
    {
        string source = _repo.WriteSource("src/App/A.cs", "class A { }");
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            ProjectPath = ProjectFile(),
            Properties = BareProperties(),
            CompileFiles = [source],
        });

        Assert.Equal("SY-NOPOLICY", Assert.Single(_repo.Build().Findings).RuleId);
    }

    [Fact]
    public void RequiredPolicyAnalyzerMissingFromARecordedProject_IsNoPolicyNamingItAndTheProject()
    {
        string[] withoutMeziantou = [.. _repo.HealthyAnalyzers().Where(a => !a.EndsWith("Meziantou.Analyzer.dll", StringComparison.Ordinal))];
        _ = AddApp(configure: p => p with { Analyzers = withoutMeziantou });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-NOPOLICY", finding.RuleId);
        Assert.Equal("Meziantou.Analyzer.dll is not loaded from a trusted path for App", finding.Message);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    // #1221: the project name comes from the build, so it reaches the SY-NOPOLICY message neutralised.
    [Fact]
    public void NoPolicyForAProjectNamedWithALineBreakAndABacktick_NamesTheProjectEscaped()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break is not valid in a Windows file name");
        string[] withoutMeziantou = [.. _repo.HealthyAnalyzers().Where(a => !a.EndsWith("Meziantou.Analyzer.dll", StringComparison.Ordinal))];
        _ = AddApp(name: "A\npp`", directory: "src/Odd", configure: p => p with { Analyzers = withoutMeziantou });

        Finding finding = Assert.Single(_repo.Build().Findings, f => f.RuleId is "SY-NOPOLICY");

        Assert.Equal("Meziantou.Analyzer.dll is not loaded from a trusted path for A\\u000App\\u0060", finding.Message);
    }

    [Theory]
    [InlineData("/sub/../Meziantou.Analyzer.dll", "contains a '.' or '..' segment", false)]
    [InlineData("\\Meziantou.Analyzer.dll", "contains '\\', which is not a path separator on this platform", true)]
    public void RequiredPolicyAnalyzerLoadedFromAnUntrustedSpelling_IsNoPolicyNamingThePathAndTheReason(string tail, string reason, bool unixOnly)
    {
        Assert.SkipWhen(unixOnly && OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string healthy = _repo.HealthyAnalyzers().Single(a => a.EndsWith("Meziantou.Analyzer.dll", StringComparison.Ordinal));
        string spelled = Path.GetDirectoryName(healthy) + tail;
        string[] swapped = [.. _repo.HealthyAnalyzers().Select(a => a == healthy ? spelled : a)];
        _ = AddApp(configure: p => p with { Analyzers = swapped });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal($"Meziantou.Analyzer.dll is not loaded from a trusted path for App; {spelled.Replace("\\", "\\\\", StringComparison.Ordinal)} {reason}", finding.Message);
    }

    // #867: the .NET SDK itself spells NetAnalyzers as `<sdk>/Sdks/Microsoft.NET.Sdk/targets/../analyzers/...`; with no link before the
    // `..` the intake collapses it and the SDK-layout trust accepts it.
    [Fact]
    public void OnUnix_TheSdksOwnDotDotSpellingOfNetAnalyzers_IsTrustedAfterIntake()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string targets = Path.Combine(_repo.NetCoreRoot, "sdk", AuditedSdk.Version, "Sdks", "Microsoft.NET.Sdk", "targets");
        _ = Directory.CreateDirectory(targets);
        string intake = TrustPathProbe.Of(targets + "/../analyzers/Microsoft.CodeAnalysis.CSharp.NetAnalyzers.dll", projectDirectory: null);
        string healthy = _repo.HealthyAnalyzers().Single(a => a.EndsWith("NetAnalyzers.dll", StringComparison.Ordinal));
        string[] swapped = [.. _repo.HealthyAnalyzers().Select(a => a == healthy ? intake : a)];
        _ = AddApp(configure: p => p with { Analyzers = swapped });

        Assert.DoesNotContain("..", intake, StringComparison.Ordinal);
        Assert.Empty(_repo.Build().Findings);
    }

    // #867: a package-owned analyzer spelled with a `..` after a link, a second-`..` link, a missing directory or an unresolvable
    // prefix keeps its spelling at intake and is refused.
    [Theory]
    [InlineData("link")]
    [InlineData("second")]
    [InlineData("missing")]
    [InlineData("cycle")]
    public void OnUnix_APackageAnalyzerSpelledWithADotDotThatIntakeKeptRaw_IsNoPolicyNamingThePathAndTheReason(string kind)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string healthy = _repo.HealthyAnalyzers().Single(a => a.EndsWith("Meziantou.Analyzer.dll", StringComparison.Ordinal));
        string folder = Path.GetDirectoryName(healthy)!;
        string parent = Path.GetDirectoryName(folder)!;
        string evil = Path.Combine(_repo.Outside, "evil", "sub");
        _ = Directory.CreateDirectory(evil);
        _ = Directory.CreateDirectory(folder);
        string via;
        switch (kind)
        {
            case "link":
                {
                    _ = Directory.CreateSymbolicLink(Path.Combine(parent, "lnk"), evil);
                    via = "lnk";
                    break;
                }

            case "second":
                {
                    _ = Directory.CreateDirectory(Path.Combine(parent, "a"));
                    _ = Directory.CreateDirectory(Path.Combine(parent, "b"));
                    _ = Directory.CreateSymbolicLink(Path.Combine(parent, "b", "lnk"), evil);
                    via = "a/../b/lnk";
                    break;
                }

            case "missing":
                {
                    via = "nothere";
                    break;
                }

            default:
                {
                    via = Path.GetRelativePath(parent, LinkCycle.In(Directory.CreateDirectory(Path.Combine(parent, "loop")).FullName)) + "/..";
                    break;
                }
        }

        string spelled = parent + "/" + via + "/../cs/Meziantou.Analyzer.dll";
        string intake = TrustPathProbe.Of(spelled, projectDirectory: null);
        string[] swapped = [.. _repo.HealthyAnalyzers().Select(a => a == healthy ? intake : a)];
        _ = AddApp(configure: p => p with { Analyzers = swapped });

        Assert.Equal(spelled, intake);
        Finding finding = Assert.Single(_repo.Build().Findings);
        Assert.Equal("SY-NOPOLICY", finding.RuleId);
        Assert.Equal($"Meziantou.Analyzer.dll is not loaded from a trusted path for App; {spelled} contains a '.' or '..' segment", finding.Message);
    }

    [Theory]
    [InlineData("Meziantou.Analyzer.dll")]
    [InlineData("Roslynator.CSharp.Analyzers.dll")]
    [InlineData("Microsoft.VisualStudio.Threading.Analyzers.CSharp.dll")]
    [InlineData("Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.dll")]
    [InlineData("Microsoft.CodeAnalysis.CSharp.NetAnalyzers.dll")]
    [InlineData("Sy11a.Analyzers.Suppressors.dll")]
    [InlineData("Sy11a.Analyzers.TestGate.dll")]
    [InlineData("Sy11a.Analyzers.Policy.dll")]
    [InlineData("Sy11a.Analyzers.Architecture.dll")]
    [InlineData("Sy11a.Metrics.dll")]
    [InlineData("YamlDotNet.dll")]
    public void EachRequiredPolicyAnalyzer_IsRequired(string dll)
    {
        string[] without = [.. _repo.HealthyAnalyzers().Where(a => !a.EndsWith(dll, StringComparison.Ordinal))];
        _ = AddApp(configure: p => p with { Analyzers = without });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal($"{dll} is not loaded from a trusted path for App", finding.Message);
    }

    [Theory]
    [InlineData("Sy11a.Analyzers.Architecture.dll")]
    [InlineData("Sy11a.Metrics.dll")]
    [InlineData("YamlDotNet.dll")]
    public void EachArchitectureAnalyzerDll_IsRequiredUnderSelfPolicyToo(string dll)
    {
        _repo.SelfPolicy = true;
        string[] without = [.. _repo.HealthyAnalyzers().Where(a => !a.EndsWith(dll, StringComparison.Ordinal))];
        _ = AddApp(configure: p => p with { Analyzers = without });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal($"{dll} is not loaded from a trusted path for App", finding.Message);
    }

    [Theory]
    [InlineData("Sy11a.Analyzers.Architecture", "src/Sy11a.Analyzers.Architecture/Sy11a.Analyzers.Architecture.csproj")]
    [InlineData("Sy11a.Metrics", "src/Sy11a.Metrics/Sy11a.Metrics.csproj")]
    public async Task ArchitectureAndMetricsProjects_AreExemptFromAllThreeDllsOnlyWithSelfPolicyAsync(string name, string projectPath)
    {
        string path = _repo.FullPath(projectPath);
        _ = _repo.WriteSource(projectPath, "<Project />");
        await _repo.TrackAsync(path);
        _repo.SelfPolicy = true;
        _ = _repo.AddScanned(name, "netstandard2.0", p => p with
        {
            ProjectPath = path,
            Analyzers = [.. p.Analyzers.Where(a => !_architectureDlls.Any(dll => a.EndsWith(dll, StringComparison.Ordinal)))],
        });

        Assert.Empty(_repo.Build().Findings);
    }

    [Theory]
    [InlineData("Sy11a.Analyzers.Architecture", "src/Sy11a.Analyzers.Architecture/Sy11a.Analyzers.Architecture.csproj")]
    [InlineData("Sy11a.Metrics", "src/Sy11a.Metrics/Sy11a.Metrics.csproj")]
    public async Task ArchitectureAndMetricsProjects_AreNotExemptWithoutSelfPolicyAsync(string name, string projectPath)
    {
        string path = _repo.FullPath(projectPath);
        _ = _repo.WriteSource(projectPath, "<Project />");
        await _repo.TrackAsync(path);
        _ = _repo.AddScanned(name, "netstandard2.0", p => p with
        {
            ProjectPath = path,
            Analyzers = [.. p.Analyzers.Where(a => !_architectureDlls.Any(dll => a.EndsWith(dll, StringComparison.Ordinal)))],
        });

        Finding[] findings = [.. _repo.Build().Findings];

        Assert.Equal(_architectureDlls.Length, findings.Length);
        Assert.All(findings, f => Assert.Equal("SY-NOPOLICY", f.RuleId));
        for (int i = 0; i < _architectureDlls.Length; i++)
        {
            Assert.Equal($"{_architectureDlls[i]} is not loaded from a trusted path for {name}", findings[i].Message);
        }
    }

    [Fact]
    public void RequiredPolicyAnalyzerLoadedFromTheRepository_DoesNotCount()
    {
        string[] fromRepository = [.. _repo.HealthyAnalyzers().Where(a => !a.EndsWith("Roslynator.CSharp.Analyzers.dll", StringComparison.Ordinal)), _repo.FullPath("tools/Roslynator.CSharp.Analyzers.dll")];
        _ = AddApp(configure: p => p with { Analyzers = fromRepository });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("Roslynator.CSharp.Analyzers.dll is not loaded from a trusted path for App", finding.Message);
    }

    [Fact]
    public void RequiredPolicyAnalyzers_AreCheckedPerProject_OneGoodProjectDoesNotCoverAnother()
    {
        _ = AddApp("Good", "src/Good");
        _ = AddApp("Bad", "src/Bad", p => p with { Analyzers = [.. p.Analyzers.Where(a => !a.EndsWith("Meziantou.Analyzer.dll", StringComparison.Ordinal))] });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(["Bad"], finding.Projects);
        Assert.Equal("src/Bad/Bad.csproj:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void WhenThePackageIsNotApplied_MissingAnalyzersAreNotReportedOnTop()
    {
        _ = AddApp(configure: p => p with { Analyzers = [], ConfigFiles = [] });

        string[] ids = [.. _repo.Build().Findings.Select(f => f.RuleId).Distinct(StringComparer.Ordinal)];

        Assert.DoesNotContain("SY-NOPOLICY", ids, StringComparer.Ordinal);
    }

    [Fact]
    public async Task SuppressorProject_IsExemptOnlyWithSelfPolicyAndTheExactTrackedPathAsync()
    {
        const string project = "src/Sy11a.Analyzers.Suppressors/Sy11a.Analyzers.Suppressors.csproj";
        string path = _repo.FullPath(project);
        _ = _repo.WriteSource(project, "<Project />");
        await _repo.TrackAsync(path);
        _repo.SelfPolicy = true;
        _ = _repo.AddScanned("Sy11a.Analyzers.Suppressors", "netstandard2.0", p => p with
        {
            ProjectPath = path,
            Analyzers = [.. p.Analyzers.Where(a => !a.EndsWith("Sy11a.Analyzers.Suppressors.dll", StringComparison.Ordinal))],
        });

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public async Task SuppressorProject_IsNotExemptWithoutSelfPolicyAsync()
    {
        const string project = "src/Sy11a.Analyzers.Suppressors/Sy11a.Analyzers.Suppressors.csproj";
        string path = _repo.FullPath(project);
        _ = _repo.WriteSource(project, "<Project />");
        await _repo.TrackAsync(path);
        _ = _repo.AddScanned("Sy11a.Analyzers.Suppressors", "netstandard2.0", p => p with
        {
            ProjectPath = path,
            Analyzers = [.. p.Analyzers.Where(a => !a.EndsWith("Sy11a.Analyzers.Suppressors.dll", StringComparison.Ordinal))],
        });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("Sy11a.Analyzers.Suppressors.dll is not loaded from a trusted path for Sy11a.Analyzers.Suppressors", finding.Message);
    }

    [Fact]
    public void SuppressorProject_IsNotExemptWhenItsProjectFileIsNotTracked()
    {
        const string project = "src/Sy11a.Analyzers.Suppressors/Sy11a.Analyzers.Suppressors.csproj";
        _ = _repo.WriteSource(project, "<Project />");
        _repo.SelfPolicy = true;
        _ = _repo.AddScanned("Sy11a.Analyzers.Suppressors", "netstandard2.0", p => p with
        {
            ProjectPath = _repo.FullPath(project),
            Analyzers = [.. p.Analyzers.Where(a => !a.EndsWith("Sy11a.Analyzers.Suppressors.dll", StringComparison.Ordinal))],
        });

        Assert.Equal("SY-NOPOLICY", Assert.Single(_repo.Build().Findings).RuleId);
    }

    [Theory]
    [InlineData("Sy11a.Analyzers.Suppressors", "src/Elsewhere/Sy11a.Analyzers.Suppressors.csproj", "Sy11a.Analyzers.Suppressors.dll")]
    [InlineData("Sy11a.Analyzers.Suppressors", "src/Sy11a.Analyzers.Suppressors/Other.csproj", "Sy11a.Analyzers.Suppressors.dll")]
    [InlineData("Meziantou.Analyzer", "src/Meziantou.Analyzer/Meziantou.Analyzer.csproj", "Meziantou.Analyzer.dll")]
    [InlineData("Meziantou.Analyzer", "src/Sy11a.Analyzers.Suppressors/Sy11a.Analyzers.Suppressors.csproj", "Meziantou.Analyzer.dll")]
    public async Task ConsumerProjectNamedLikeARequiredAnalyzer_IsNeverExemptAsync(string name, string projectPath, string dll)
    {
        string path = _repo.FullPath(projectPath);
        _ = _repo.WriteSource(projectPath, "<Project />");
        await _repo.TrackAsync(path);
        _repo.SelfPolicy = true;
        _ = _repo.AddScanned(name, "net10.0", p => p with
        {
            ProjectPath = path,
            Analyzers = [.. p.Analyzers.Where(a => !a.EndsWith(dll, StringComparison.Ordinal))],
        });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal($"{dll} is not loaded from a trusted path for {name}", finding.Message);
    }

    // ---- SY-POLICYVERSION: the lint's embedded version is the only expected one ----

    // The second row fails on 78e632bb (#1246 review, minor 3): the raw recorded version put its line breaks into the message.
    [Theory]
    [InlineData("0.0.1", "0.0.1")]
    [InlineData("\n0.0.1\n", "\\u000A0.0.1\\u000A")]
    public void ProjectOnAnotherPackageVersion_IsAFindingNamingBothVersions(string recorded, string shown)
    {
        _ = AddApp(configure: p => p with { Properties = With(p, "Sy11aAnalyzersVersion", recorded) });

        IReadOnlyList<Finding> findings = Of("SY-POLICYVERSION");

        Finding finding = Assert.Single(findings);
        Assert.Equal(
            $"App uses Sy11a.Analyzers {shown}; the gate's lint is {AuditedSdk.PackageVersion}, the package is {shown}; use matching versions",
            finding.Message);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void ProjectOnTheEmbeddedVersion_IsNotAFinding_EvenInADifferentCase()
    {
        _ = AddApp(configure: p => p with { Properties = With(p, "Sy11aAnalyzersVersion", AuditedSdk.PackageVersion.ToUpperInvariant()) });

        Assert.Empty(Of("SY-POLICYVERSION"));
    }

    [Fact]
    public void TwoVersionsInOneRun_AreBothFindings_EachNamingItsOwnVersion()
    {
        _ = AddApp("Old", "src/Old", p => p with { Properties = With(p, "Sy11aAnalyzersVersion", "0.0.1") });
        _ = AddApp("Newer", "src/Newer", p => p with { Properties = With(p, "Sy11aAnalyzersVersion", "999.0.0") });
        _ = AddApp("Current", "src/Current");

        IReadOnlyList<Finding> findings = Of("SY-POLICYVERSION");

        Assert.Equal(2, findings.Count);
        Assert.Contains(findings, f => f.Message.StartsWith("Old uses Sy11a.Analyzers 0.0.1;", StringComparison.Ordinal));
        Assert.Contains(findings, f => f.Message.StartsWith("Newer uses Sy11a.Analyzers 999.0.0;", StringComparison.Ordinal));
    }

    [Fact]
    public void PartialRunWithOneOldProject_IsStillAFinding_TheLintVersionDecidesNotTheMajority()
    {
        // The earlier "most common version wins" tie-break (and reading Directory.Packages.props) is gone:
        // a partial --affected run with one old project must not pass as the expected version.
        _ = AddApp("Old", "src/Old", p => p with { Properties = With(p, "Sy11aAnalyzersVersion", "0.0.1") });

        Assert.Equal(["Old"], Assert.Single(Of("SY-POLICYVERSION")).Projects);
    }

    // ---- SY-VERSIONOVERRIDE ----

    private static Dictionary<string, string> Override(string version) =>
        new(StringComparer.OrdinalIgnoreCase) { ["Sy11a.Analyzers"] = version };

    [Fact]
    public void VersionOverrideAttribute_IsLocatedAtThePackageReferenceLine()
    {
        _ = _repo.WriteSource("Directory.Build.props",
            "<Project>",
            "  <ItemGroup>",
            "    <PackageReference Include=\"Sy11a.Analyzers\" VersionOverride=\"1.0.0\" />",
            "  </ItemGroup>",
            "</Project>");
        _ = AddApp(configure: p => p with { VersionOverrides = Override("1.0.0") });

        Finding finding = Assert.Single(Of("SY-VERSIONOVERRIDE"));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
        Assert.Equal($"Sy11a.Analyzers is pinned to 1.0.0 by VersionOverride; the run expects {AuditedSdk.PackageVersion}", finding.Message);
    }

    [Fact]
    public void VersionOverrideOnUpdate_IsLocatedAtTheUpdateLine()
    {
        _ = _repo.WriteSource("src/App/App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\">",
            "  <ItemGroup>",
            "    <PackageReference Update=\"Sy11a.Analyzers\" VersionOverride=\"2.0.0\" />",
            "  </ItemGroup>",
            "</Project>");
        _ = AddApp(configure: p => p with { VersionOverrides = Override("2.0.0") });

        Assert.Equal("src/App/App.csproj:3:5", FindingFormat.Where(Assert.Single(Of("SY-VERSIONOVERRIDE"))));
    }

    // Where the SY-VERSIONOVERRIDE finding stands when Directory.Build.props pins Sy11a.Analyzers to `version` by the
    // package reference `reference` (its lines), the one entry of its one item group.
    private string WhereTheOverrideOf(string version, params string[] reference)
    {
        _ = _repo.WriteSource("Directory.Build.props", ["<Project>", "  <ItemGroup>", .. reference, "  </ItemGroup>", "</Project>"]);
        _ = AddApp(configure: p => p with { VersionOverrides = Override(version) });

        return FindingFormat.Where(Assert.Single(Of("SY-VERSIONOVERRIDE")));
    }

    // Fails on 52bed11c (#1246): the child element was not read and the finding fell back to src/App/App.csproj:1:1.
    [Fact]
    public void VersionOverrideAsAChildElement_IsLocatedAtThePackageReferenceLine()
    {
        Assert.Equal(
            "Directory.Build.props:3:5",
            WhereTheOverrideOf(
                "1.0.0",
                "    <PackageReference Include=\"Sy11a.Analyzers\">",
                "      <VersionOverride>1.0.0</VersionOverride>",
                "    </PackageReference>"));
    }

    // Fails on 52bed11c (#1246): the open tag runs over three lines; only its first line was read, so the
    // VersionOverride on the third went unseen and the finding fell back to src/App/App.csproj:1:1.
    [Fact]
    public void VersionOverrideInAnOpenTagOverTheLines_IsLocatedAtTheOpenLine()
    {
        Assert.Equal(
            "Directory.Build.props:3:5",
            WhereTheOverrideOf(
                "1.0",
                "    <PackageReference",
                "      Include=\"Sy11a.Analyzers\"",
                "      VersionOverride=\"1.0\" />"));
    }

    // Fails on 52bed11c (#1246): XML allows whitespace around the '='; the attribute was read only when '=' followed
    // the name directly.
    [Fact]
    public void VersionOverrideWithSpacesAroundTheEquals_IsLocatedAtThePackageReferenceLine()
    {
        Assert.Equal(
            "Directory.Build.props:3:5",
            WhereTheOverrideOf("1.0", "    <PackageReference Include=\"Sy11a.Analyzers\" VersionOverride = \"1.0\" />"));
    }

    [Fact]
    public void VersionOverrideOfAnotherPackage_IsNotAFinding()
    {
        _ = AddApp(configure: p => p with { VersionOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Other.Package"] = "1.0.0" } });

        Assert.Empty(Of("SY-VERSIONOVERRIDE"));
    }

    [Theory]
    [InlineData("true", null, true)]
    [InlineData("True", "", true)]
    [InlineData("true", "true", true)]
    [InlineData("true", "false", false)]
    [InlineData("true", "FALSE", false)]
    [InlineData("", null, false)]
    [InlineData("false", null, false)]
    public void CentralPackageManagement_NeedsTheVersionOverrideSwitchedOff(string manage, string? central, bool finding)
    {
        _ = AddApp(configure: p =>
        {
            Dictionary<string, string> properties = With(p, "ManagePackageVersionsCentrally", manage);
            properties["CentralPackageVersionOverrideEnabled"] = central ?? string.Empty;
            return p with { Properties = properties };
        });

        IReadOnlyList<Finding> findings = Of("SY-VERSIONOVERRIDE");

        Assert.Equal(finding ? 1 : 0, findings.Count);
        Assert.All(findings, f => Assert.StartsWith("ManagePackageVersionsCentrally=true allows VersionOverride", f.Message, StringComparison.Ordinal));
        Assert.All(findings, f => Assert.Equal("Directory.Packages.props:1:1", FindingFormat.Where(f)));
    }

    [Fact]
    public void CentralOverrideSwitchedOnInDirectoryPackagesProps_IsLocatedAtThatElement()
    {
        _ = _repo.WriteSource("Directory.Packages.props",
            "<Project>",
            "  <PropertyGroup>",
            "    <CentralPackageVersionOverrideEnabled>true</CentralPackageVersionOverrideEnabled>",
            "  </PropertyGroup>",
            "</Project>");
        _ = AddApp(configure: p => p with { Properties = With(p, "ManagePackageVersionsCentrally", "true") });

        Finding finding = Assert.Single(Of("SY-VERSIONOVERRIDE"));

        Assert.Equal("Directory.Packages.props:3:5", FindingFormat.Where(finding));
    }

    // ---- SY-SDKPIN ----

    [Fact]
    public void NoGlobalJson_IsOneRunLevelFinding_NotOnePerProject()
    {
        File.Delete(_repo.FullPath("global.json"));
        _ = AddApp("One", "src/One");
        _ = AddApp("Two", "src/Two");

        Finding finding = Assert.Single(Of("SY-SDKPIN"));

        Assert.Equal("no global.json pins the SDK" + Suffix, finding.Message);
        Assert.Equal("global.json:1:1", FindingFormat.Where(finding));
        Assert.Empty(finding.Projects);
    }

    [Fact]
    public void GlobalJsonWithoutSdkVersion_IsAFinding()
    {
        WriteGlobalJson("""{ "sdk": { "rollForward": "latestPatch" } }""");
        _ = AddApp();

        Finding finding = Assert.Single(Of("SY-SDKPIN"));

        Assert.Equal("global.json has no sdk.version" + Suffix, finding.Message);
    }

    [Theory]
    [InlineData("latestPatch")]
    [InlineData("patch")]
    [InlineData("disable")]
    [InlineData("LATESTPATCH")]
    public void RollForwardThatKeepsTheBand_Passes(string rollForward)
    {
        WriteGlobalJson(TestRepo.GlobalJson(AuditedSdk.Version, rollForward));
        _ = AddApp();

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void GlobalJsonWithoutRollForward_Passes()
    {
        WriteGlobalJson($$"""{ "sdk": { "version": "{{AuditedSdk.Version}}" } }""");
        _ = AddApp();

        Assert.Empty(_repo.Build().Findings);
    }

    [Theory]
    [InlineData("latestFeature")]
    [InlineData("major")]
    [InlineData("latestMajor")]
    [InlineData("minor")]
    [InlineData("latestMinor")]
    public void RollForwardThatLeavesTheBand_IsAFinding(string rollForward)
    {
        WriteGlobalJson(TestRepo.GlobalJson(AuditedSdk.Version, rollForward));
        _ = AddApp();

        Finding finding = Assert.Single(Of("SY-SDKPIN"));

        Assert.Equal($"global.json rollForward is '{rollForward}'; allowed values for the audited policy are disable, patch, latestPatch", finding.Message);
        Assert.StartsWith("global.json:1:", FindingFormat.Where(finding), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("true")]
    [InlineData("[\"latestPatch\"]")]
    public void NonStringRollForward_IsAFinding(string value)
    {
        WriteGlobalJson($$"""{ "sdk": { "version": "{{AuditedSdk.Version}}", "rollForward": {{value}} } }""");
        _ = AddApp();

        Finding finding = Assert.Single(Of("SY-SDKPIN"));

        Assert.Equal("global.json rollForward must be a string" + Suffix, finding.Message);
    }

    [Fact]
    public void CommentsAndTrailingCommas_AreParsed()
    {
        WriteGlobalJson($$"""
            {
              // pinned
              "sdk": {
                "version": "{{AuditedSdk.Version}}", /* band */
                "rollForward": "latestPatch",
              },
            }
            """);
        _ = AddApp();

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void GlobalJsonThatIsNotJson_IsAFinding()
    {
        WriteGlobalJson("{ not json");
        _ = AddApp();

        Assert.Equal("global.json is not valid JSON" + Suffix, Assert.Single(Of("SY-SDKPIN")).Message);
    }

    [Fact]
    public void GlobalJsonWithADuplicateKey_IsNotValidJson()
    {
        WriteGlobalJson($$"""{ "sdk": { "version": "{{AuditedSdk.Version}}", "version": "9.0.100" } }""");
        _ = AddApp();

        Assert.Equal("global.json is not valid JSON" + Suffix, Assert.Single(Of("SY-SDKPIN")).Message);
    }

    [Fact]
    public void SdkVersionInAnotherBand_IsAFindingNamingBothBands()
    {
        WriteGlobalJson(TestRepo.GlobalJson("9.0.100"));
        _ = AddApp();

        Finding finding = Assert.Single(Of("SY-SDKPIN"));

        Assert.Equal(
            $"global.json sdk.version is 9.0.100 (band 9.0.1); the audited band is {AuditedBand} (from {AuditedSdk.Version})" + Suffix,
            finding.Message);
    }

    [Fact]
    public void SdkVersionWithAPatchDifferenceInTheSameBand_Passes()
    {
        WriteGlobalJson(TestRepo.GlobalJson(AuditedBandOtherPatch));
        _ = AddApp();

        Assert.Empty(_repo.Build().Findings);
    }

    [Theory]
    [InlineData("""["$host$"]""", false)]
    [InlineData("""["x"]""", true)]
    [InlineData("""[".dotnet"]""", true)]
    [InlineData("[]", true)]
    [InlineData("""["$host$", ".dotnet"]""", true)]
    [InlineData("\".dotnet\"", true)]
    [InlineData("""["$HOST$"]""", true)]
    public void SdkPaths_OnlyExactlyTheHostPasses(string paths, bool finding)
    {
        WriteGlobalJson($$"""{ "sdk": { "version": "{{AuditedSdk.Version}}", "paths": {{paths}} } }""");
        _ = AddApp();

        IReadOnlyList<Finding> findings = Of("SY-SDKPIN");

        Assert.Equal(finding ? 1 : 0, findings.Count);
        Assert.All(findings, f => Assert.StartsWith("global.json sdk.paths overrides the host install", f.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void NestedGlobalJson_IsCheckedPerProjectDirectory()
    {
        WriteGlobalJson(TestRepo.GlobalJson(AuditedSdk.Version, "major"), "src/Nested");
        _ = AddApp("Nested", "src/Nested");
        _ = AddApp("Plain", "src/Plain");

        Finding finding = Assert.Single(Of("SY-SDKPIN"));

        Assert.StartsWith("src/Nested/global.json rollForward is 'major'", finding.Message, StringComparison.Ordinal);
        Assert.StartsWith("src/Nested/global.json:", FindingFormat.Where(finding), StringComparison.Ordinal);
    }

    [Fact]
    public void TheSameGlobalJsonSeenByTwoProjects_IsOneFinding()
    {
        WriteGlobalJson(TestRepo.GlobalJson(AuditedSdk.Version, "major"));
        _ = AddApp("One", "src/One");
        _ = AddApp("Two", "src/Two");

        _ = Assert.Single(Of("SY-SDKPIN"));
    }

    // ---- SY-SDK, the lint side: the SDK that actually built the project ----

    [Fact]
    public void BuildSdkInAnotherBand_IsAFindingAtTheProjectsGlobalJson()
    {
        ForgetTheLintSideSdk();
        _ = AddApp(configure: p => p with { Properties = With(p, "Sy11aSdkDirVersion", "9.0.100") });

        Finding finding = Assert.Single(Of("SY-SDK"));

        Assert.Equal(
            $"the project is built against SDK 9.0.100; the lint was audited against {AuditedSdk.Version} ({AuditedBand})",
            finding.Message);
        Assert.Equal("global.json:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void BuildSdkInTheSameBandWithAnotherPatch_Passes()
    {
        ForgetTheLintSideSdk();
        _ = AddApp(configure: p => p with { Properties = With(p, "Sy11aSdkDirVersion", AuditedBandOtherPatch) });

        Assert.Empty(Of("SY-SDK"));
    }

    [Theory]
    [InlineData("not-a-version")]
    [InlineData("10.0")]
    [InlineData("v10.0.106")]
    public void UnparseableBuildSdk_IsAFinding(string sdk)
    {
        ForgetTheLintSideSdk();
        _ = AddApp(configure: p => p with { Properties = With(p, "Sy11aSdkDirVersion", sdk) });

        Finding finding = Assert.Single(Of("SY-SDK"));

        Assert.StartsWith($"the project is built against SDK {sdk};", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NoRecordedSdkAtAll_IsAFindingNamingUnknown()
    {
        ForgetTheLintSideSdk();
        _ = AddApp(configure: p => p with { Properties = Without(p, "Sy11aSdkDirVersion", "NETCoreSdkVersion") });

        Assert.StartsWith("the project is built against SDK unknown;", Assert.Single(Of("SY-SDK")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyReservedSdkRecord_IsAFindingNamingUnknown()
    {
        ForgetTheLintSideSdk();
        _ = AddApp(configure: p => p with { Properties = With(p, "Sy11aSdkDirVersion", string.Empty) });

        Assert.StartsWith("the project is built against SDK unknown;", Assert.Single(Of("SY-SDK")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AbsentReservedSdkRecord_FallsBackToTheNetCoreSdkVersion()
    {
        ForgetTheLintSideSdk();
        _ = AddApp(configure: p => p with { Properties = Without(p, "Sy11aSdkDirVersion") });

        Assert.Empty(Of("SY-SDK"));
    }

    [Fact]
    public void BuildSdkInAnotherBandNextToALintSideSdk_IsReportedAsTheMismatchOnce()
    {
        _ = AddApp(configure: p => p with { Properties = With(p, "Sy11aSdkDirVersion", "9.0.100") });

        Finding finding = Assert.Single(Of("SY-SDK"));

        Assert.StartsWith("the build's MSBuild SDK is 9.0.100; the lint-side dotnet --version reported", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectThatOverridesNetCoreSdkVersion_DoesNotDodgeTheReservedRecord()
    {
        ForgetTheLintSideSdk();
        _ = AddApp(configure: p => p with { Properties = With(With(p, "NETCoreSdkVersion", AuditedSdk.Version), "Sy11aSdkDirVersion", "9.0.100") });

        _ = Assert.Single(Of("SY-SDK"));
    }

    [Fact]
    public void ProjectThatOverridesTheAuditedSdkVersion_IsStillJudgedAgainstTheLintsAuditedSdk()
    {
        ForgetTheLintSideSdk();
        _ = AddApp(configure: p => p with
        {
            Properties = With(With(p, "Sy11aAuditedSdkVersion", "9.0.100"), "Sy11aSdkDirVersion", "9.0.100"),
        });

        _ = Assert.Single(Of("SY-SDK"));
    }

    [Fact]
    public void LintSideSdkThatDiffersFromTheBuildsSdk_IsAFindingAtGlobalJson()
    {
        _repo.Trust = new TrustRoots(_repo.PackagesRoot, _repo.NetCoreRoot, "10.0.199", _repo.Root);
        _ = AddApp();

        Finding finding = Assert.Single(Of("SY-SDK"));

        Assert.Equal(
            $"the build's MSBuild SDK is {AuditedSdk.Version}; the lint-side dotnet --version reported 10.0.199; pin the SDK the policy was audited against with rollForward latestPatch",
            finding.Message);
        Assert.Equal("global.json:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void LintSideSdkThatEqualsTheBuildsSdk_Passes()
    {
        _ = AddApp();

        Assert.Empty(_repo.Build().Findings);
    }
}
