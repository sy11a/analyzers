using System.Globalization;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace Sy11a.Analyzers.Tests;

public sealed class PackageTests(PackageFixture package)
{
    private static readonly string[] _analyzerIds =
    [
        "Meziantou.Analyzer",
        "Microsoft.VisualStudio.Threading.Analyzers",
        "Roslynator.Analyzers",
        "Microsoft.CodeAnalysis.BannedApiAnalyzers",
    ];

    [Fact]
    public void Nupkg_ContainsBuildAssetsAndOnlyEmptyLibPlaceholder()
    {
        using ZipArchive archive = ZipFile.OpenRead(package.PackagePath);
        List<string> entries = [.. archive.Entries.Select(e => e.FullName)];

        Assert.Contains("build/Sy11a.Analyzers.props", entries, StringComparer.Ordinal);
        Assert.Contains("build/Sy11a.Analyzers.targets", entries, StringComparer.Ordinal);
        Assert.Contains("buildTransitive/Sy11a.Analyzers.props", entries, StringComparer.Ordinal);
        Assert.Contains("buildTransitive/Sy11a.Analyzers.targets", entries, StringComparer.Ordinal);
        Assert.Contains("buildTransitive/Sy11a.Analyzers.globalconfig", entries, StringComparer.Ordinal);
        Assert.Contains("buildTransitive/Sy11a.Analyzers.TestProjects.globalconfig", entries, StringComparer.Ordinal);
        Assert.Contains("buildTransitive/BannedSymbols.Sy11a.TestProjects.txt", entries, StringComparer.Ordinal);
        Assert.Contains("buildTransitive/BannedSymbols.Production.txt", entries, StringComparer.Ordinal);
        ZipArchiveEntry libEntry = Assert.Single(archive.Entries, e => e.FullName.StartsWith("lib/", StringComparison.Ordinal));
        Assert.Equal("lib/netstandard2.0/_._", libEntry.FullName);
        Assert.Equal(0, libEntry.Length);
        Assert.DoesNotContain(entries, e => e.StartsWith("content/", StringComparison.Ordinal));
    }

    // 0003 T08: the architecture analyzer ships with its two runtime assemblies next to the package's other analyzers.
    [Fact]
    public void Nupkg_ContainsTheArchitectureAnalyzerWithItsRuntimeAssembliesInTheAnalyzersFolder()
    {
        using ZipArchive archive = ZipFile.OpenRead(package.PackagePath);
        string[] analyzers =
        [
            .. archive.Entries
                .Where(e => e.FullName.StartsWith("analyzers/", StringComparison.Ordinal) && e.FullName.EndsWith(".dll", StringComparison.Ordinal))
                .Select(e => e.FullName)
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal(
            [
                "analyzers/dotnet/cs/Sy11a.Analyzers.Architecture.dll",
                "analyzers/dotnet/cs/Sy11a.Analyzers.Policy.dll",
                "analyzers/dotnet/cs/Sy11a.Analyzers.Suppressors.dll",
                "analyzers/dotnet/cs/Sy11a.Analyzers.TestGate.dll",
                "analyzers/dotnet/cs/Sy11a.Metrics.dll",
                "analyzers/dotnet/cs/YamlDotNet.dll",
            ],
            analyzers);

        ZipArchiveEntry yaml = Assert.Single(archive.Entries, e => string.Equals(e.FullName, "analyzers/dotnet/cs/YamlDotNet.dll", StringComparison.Ordinal));
        using MemoryStream bytes = new();
        using (Stream stream = yaml.Open())
        {
            stream.CopyTo(bytes);
        }

        using PEReader peReader = new(new MemoryStream(bytes.ToArray()));
        MetadataReader reader = peReader.GetMetadataReader();
        Assert.Equal("YamlDotNet", reader.GetString(reader.GetAssemblyDefinition().Name));
    }

    // The packed schema is the analyzer project's own file, byte for byte (R-030).
    [Fact]
    public void Nupkg_SchemaIsTheArchitectureAnalyzersSchema()
    {
        using ZipArchive archive = ZipFile.OpenRead(package.PackagePath);
        ZipArchiveEntry entry = Assert.Single(archive.Entries, e => string.Equals(e.FullName, "schema/architecture.schema.json", StringComparison.Ordinal));
        using StreamReader reader = new(entry.Open());

        string expected = File.ReadAllText(Path.Combine(package.RepositoryRoot, "src", "Sy11a.Analyzers.Architecture", "architecture.schema.json"));
        Assert.Equal(expected, reader.ReadToEnd());
    }

    // YamlDotNet and Sy11a.Metrics travel inside the analyzers folder: the only dependencies are the pinned analyzers.
    [Fact]
    public void Nupkg_NuspecDependsOnThePinnedAnalyzersOnly()
    {
        using ZipArchive archive = ZipFile.OpenRead(package.PackagePath);
        ZipArchiveEntry nuspecEntry = Assert.Single(archive.Entries, e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal));
        using Stream stream = nuspecEntry.Open();
        string[] ids =
        [
            .. XDocument.Load(stream)
                .Descendants()
                .Where(e => e.Name.LocalName is "dependency")
                .Select(e => (string)e.Attribute("id")!)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal([.. _analyzerIds.Order(StringComparer.Ordinal)], ids);
    }

    [Fact]
    public void Nupkg_NuspecPinsAnalyzersToExactVersionsFromDirectoryPackagesProps()
    {
        Dictionary<string, string> expected = XDocument.Load(Path.Combine(package.RepositoryRoot, "Directory.Packages.props"))
            .Descendants("PackageVersion")
            .Where(e => _analyzerIds.Contains((string)e.Attribute("Include")!, StringComparer.Ordinal))
            .ToDictionary(e => (string)e.Attribute("Include")!, e => (string)e.Attribute("Version")!, StringComparer.Ordinal);

        using ZipArchive archive = ZipFile.OpenRead(package.PackagePath);
        ZipArchiveEntry nuspecEntry = Assert.Single(archive.Entries, e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal));
        using Stream stream = nuspecEntry.Open();
        Dictionary<string, List<string>> dependencies = XDocument.Load(stream)
            .Descendants()
            .Where(e => e.Name.LocalName is "dependency")
            .GroupBy(e => (string)e.Attribute("id")!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => (string)e.Attribute("version")!).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

        foreach (string id in _analyzerIds)
        {
            string version = Assert.Single(dependencies[id]);
            Assert.Matches(@"^\[\d+\.\d+\.\d+\]$", version);
            Assert.Equal(expected[id], version);
        }
    }

    [Fact]
    public void Nupkg_ContainsTheGeneratedPropsWithTheVersionAndTheAuditedSdk()
    {
        using ZipArchive archive = ZipFile.OpenRead(package.PackagePath);
        ZipArchiveEntry entry = Assert.Single(archive.Entries, e => string.Equals(e.FullName, "buildTransitive/Sy11a.Analyzers.Generated.props", StringComparison.Ordinal));
        using Stream stream = entry.Open();

        Dictionary<string, string> values = XDocument.Load(stream)
            .Descendants("PropertyGroup")
            .Elements()
            .ToDictionary(e => e.Name.LocalName, e => e.Value, StringComparer.Ordinal);

        Assert.Equal(package.PackageVersion, values["Sy11aAnalyzersVersion"]);
        Assert.Equal(ReadAuditedSdkVersion(), values["Sy11aAuditedSdkVersion"]);
    }

    [Fact]
    public async Task Consumer_RecordsThePackageVersionTheAuditedSdkAndThePackageDirAsync()
    {
        using Consumer consumer = package.CreateConsumer("Clean");
        CommandResult restore = await consumer.RunAsync("restore");
        Assert.True(restore.ExitCode is 0, restore.Describe());

        CommandResult result = await consumer.RunAsync(
            "msbuild",
            "-getProperty:Sy11aAnalyzersVersion,Sy11aAuditedSdkVersion,Sy11aAnalyzersPackageDir");
        Assert.True(result.ExitCode is 0, result.Describe());

        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement properties = json.RootElement.GetProperty("Properties");
        Assert.Equal(package.PackageVersion, properties.GetProperty("Sy11aAnalyzersVersion").GetString());
        Assert.Equal(ReadAuditedSdkVersion(), properties.GetProperty("Sy11aAuditedSdkVersion").GetString());
        string packageDir = properties.GetProperty("Sy11aAnalyzersPackageDir").GetString()!;
        Assert.StartsWith(consumer.PackagesPath, packageDir, StringComparison.Ordinal);
        Assert.Contains("buildTransitive", packageDir, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConsumerWhoseAuditedSdkIsInAnotherBand_FailsWithSySdkAsync()
    {
        using Consumer consumer = package.CreateConsumer("Clean");

        CommandResult result = await consumer.RunAsync("build", "-p:Sy11aAuditedSdkVersion=9.0.100");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.True(result.Output.Contains(": error SY-SDK:", StringComparison.Ordinal), result.Describe());
    }

    [Fact]
    public async Task ConsumerWhoseAuditedSdkDiffersOnlyInThePatch_BuildsAsync()
    {
        using Consumer consumer = package.CreateConsumer("Clean");

        CommandResult result = await consumer.RunAsync("build", "-p:Sy11aAuditedSdkVersion=" + OtherPatchOfTheAuditedBand(ReadAuditedSdkVersion()));

        Assert.True(result.ExitCode is 0, result.Describe());
        AssertNoDiagnostic(result, "SY-SDK");
    }

    [Fact]
    public async Task CleanConsumer_BuildsSuccessfullyAsync()
    {
        using Consumer consumer = package.CreateConsumer("Clean");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is 0, result.Describe());
    }

    [Fact]
    public async Task SdkRuleViolation_FailsBuildWithErrorAsync()
    {
        using Consumer consumer = package.CreateConsumer("ViolationSdk");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.True(result.Output.Contains(": error CA1822:", StringComparison.Ordinal), result.Describe());
    }

    [Fact]
    public async Task MeziantouRuleViolation_FailsBuildWithErrorAsync()
    {
        using Consumer consumer = package.CreateConsumer("ViolationMeziantou");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.True(result.Output.Contains(": error MA0002:", StringComparison.Ordinal), result.Describe());
    }

    [Fact]
    public async Task Consumer_GetsPolicyPropertiesAndGlobalConfigAsync()
    {
        using Consumer consumer = package.CreateConsumer("Clean");
        CommandResult restore = await consumer.RunAsync("restore");
        Assert.True(restore.ExitCode is 0, restore.Describe());

        CommandResult result = await consumer.RunAsync(
            "msbuild",
            "-t:Sy11aAddTestProjectsGlobalConfig",
            "-getProperty:AnalysisLevel,TreatWarningsAsErrors,EnforceCodeStyleInBuild,GenerateDocumentationFile,WarningsAsErrors",
            "-getItem:GlobalAnalyzerConfigFiles,EditorConfigFiles");
        Assert.True(result.ExitCode is 0, result.Describe());

        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement properties = json.RootElement.GetProperty("Properties");
        Assert.Equal("11.0-all", properties.GetProperty("AnalysisLevel").GetString());
        Assert.Equal("true", properties.GetProperty("GenerateDocumentationFile").GetString());
        Assert.Equal("true", properties.GetProperty("TreatWarningsAsErrors").GetString());
        Assert.Equal("true", properties.GetProperty("EnforceCodeStyleInBuild").GetString());

        string[] warningsAsErrors = properties.GetProperty("WarningsAsErrors").GetString()!.Split(';');
        Assert.Contains("CS8032", warningsAsErrors, StringComparer.Ordinal);
        Assert.Contains("CS9057", warningsAsErrors, StringComparer.Ordinal);
        Assert.Contains("AD0001", warningsAsErrors, StringComparer.Ordinal);

        List<string> globalConfigs = ReadFullPaths(json.RootElement, "GlobalAnalyzerConfigFiles");
        Assert.Contains(
            globalConfigs,
            p => p.StartsWith(consumer.PackagesPath, StringComparison.Ordinal)
                && p.EndsWith("Sy11a.Analyzers.globalconfig", StringComparison.Ordinal));

        Assert.DoesNotContain(
            ReadFullPaths(json.RootElement, "EditorConfigFiles"),
            p => p.EndsWith("Sy11a.Analyzers.TestProjects.globalconfig", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TestProjectConsumer_GetsTheTestProjectsGlobalConfigAsync()
    {
        using Consumer consumer = package.CreateConsumer("ViolationTestProject");
        CommandResult restore = await consumer.RunAsync("restore");
        Assert.True(restore.ExitCode is 0, restore.Describe());

        CommandResult result = await consumer.RunAsync("msbuild", "-t:Sy11aAddTestProjectsGlobalConfig", "-getItem:EditorConfigFiles");
        Assert.True(result.ExitCode is 0, result.Describe());

        using JsonDocument json = JsonDocument.Parse(result.Output);
        Assert.Contains(
            ReadFullPaths(json.RootElement, "EditorConfigFiles"),
            p => p.StartsWith(consumer.PackagesPath, StringComparison.Ordinal)
                && p.EndsWith("Sy11a.Analyzers.TestProjects.globalconfig", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Xunit3Consumer_WithoutIsTestProject_GetsTheTestProjectsGlobalConfigAsync()
    {
        using Consumer consumer = package.CreateConsumer("ViolationXunit3Project");
        CommandResult restore = await consumer.RunAsync("restore");
        Assert.True(restore.ExitCode is 0, restore.Describe());

        CommandResult result = await consumer.RunAsync("msbuild", "-t:Sy11aAddTestProjectsGlobalConfig", "-getProperty:IsTestProject,IsTestingPlatformApplication", "-getItem:EditorConfigFiles");
        Assert.True(result.ExitCode is 0, result.Describe());

        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement properties = json.RootElement.GetProperty("Properties");
        Assert.NotEqual("true", properties.GetProperty("IsTestProject").GetString(), StringComparer.Ordinal);
        Assert.Equal("true", properties.GetProperty("IsTestingPlatformApplication").GetString());
        Assert.Contains(
            ReadFullPaths(json.RootElement, "EditorConfigFiles"),
            p => p.StartsWith(consumer.PackagesPath, StringComparison.Ordinal)
                && p.EndsWith("Sy11a.Analyzers.TestProjects.globalconfig", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Xunit3Consumer_ConfigureAwaitFalse_FailsWithRcs1090OnlyAsync()
    {
        using Consumer consumer = package.CreateConsumer("ViolationXunit3Project");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.True(result.Output.Contains(": error RCS1090:", StringComparison.Ordinal), result.Describe());
        AssertNoDiagnostic(result, "CA2007", "MA0004", "VSTHRD111", "CA1707");
    }

    [Fact]
    public async Task TestProjectConsumer_ConfigureAwaitFalse_FailsWithRcs1090OnlyAsync()
    {
        using Consumer consumer = package.CreateConsumer("ViolationTestProject");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.True(result.Output.Contains(": error RCS1090:", StringComparison.Ordinal), result.Describe());
        AssertNoDiagnostic(result, "CA2007", "MA0004", "VSTHRD111");
    }

    [Fact]
    public async Task LibraryConsumer_MissingConfigureAwait_FailsWithCa2007Async()
    {
        using Consumer consumer = package.CreateConsumer("ViolationConfigureAwait");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.True(result.Output.Contains(": error CA2007:", StringComparison.Ordinal), result.Describe());
        AssertNoDiagnostic(result, "MA0004", "VSTHRD111", "RCS1090");
    }

    [Fact]
    public async Task DisabledByDefaultRule_IsAnErrorInAConsumerAsync()
    {
        using Consumer consumer = package.CreateConsumer("ViolationDisabledByDefault");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.True(result.Output.Contains(": error MA0175:", StringComparison.Ordinal), result.Describe());
    }

    [Fact]
    public async Task ImplicitTypeLocal_FailsWithIde0008Async()
    {
        using Consumer consumer = package.CreateConsumer("ViolationVar");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.True(result.Output.Contains(": error IDE0008:", StringComparison.Ordinal), result.Describe());
    }

    [Fact]
    public async Task TestProject_UsingBannedTestLibraries_FailsWithRs0030ForEveryListEntryAsync()
    {
        using Consumer consumer = package.CreateConsumer("BannedSymbolsTestProject");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        AssertEveryBannedSymbolListEntryReported(result);
        AssertNoOtherErrors(result, vstestShape: true);
    }

    [Fact]
    public async Task TestProject_CallingExtensionMethodFromBannedNamespace_FailsWithRs0030Async()
    {
        CommandResult result = await BuildFailingWithRs0030InUsageAsync("BannedSymbolsExtensionMember", "Assertion libraries are banned in tests");

        AssertNoOtherErrors(result, vstestShape: true);
    }

    [Fact]
    public async Task Xunit3TestProject_UsingBannedTestLibraries_FailsWithRs0030ForEveryListEntryAsync()
    {
        using Consumer consumer = package.CreateConsumer("BannedSymbolsXunit3Project");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        AssertEveryBannedSymbolListEntryReported(result);
        AssertNoOtherErrors(result);
    }

    // The consumers a ban list does not cover build without RS0030: a production project using the symbols the test lists ban,
    // and a test project calling Path.IsPathRooted (#1118: that ban is in the production list only).
    [Theory]
    [InlineData("BannedSymbolsProduction")]
    [InlineData("BannedSymbolsTestProjectIsPathRooted")]
    public async Task ConsumerTheBanListsDoNotCover_BuildsWithoutRs0030Async(string consumerName)
    {
        using Consumer consumer = package.CreateConsumer(consumerName);

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is 0, result.Describe());
        AssertNoDiagnostic(result, "RS0030");
    }

    // #1118: Path.IsPathRooted is banned in production code only (BannedSymbols.Production.txt). #1329: the message also names
    // the guard shape, Path.GetFullPath(path, base) plus a containment check.
    [Fact]
    public async Task ProductionProject_CallingPathIsPathRooted_FailsWithRs0030Async()
    {
        CommandResult result = await BuildFailingWithRs0030InUsageAsync(
            "BannedSymbolsProductionIsPathRooted",
            "Path.IsPathFullyQualified",
            "Path.GetFullPath(path, base)");

        AssertNoOtherErrors(result);
    }

    [Fact]
    public async Task Xunit3Consumer_PublicCollectionDefinitionAndFixtures_BuildsAndSys0001SuppressesCa1515Async()
    {
        using Consumer consumer = package.CreateConsumer("Xunit3PublicFixtures");
        string errorLog = Path.Combine(consumer.ProjectDirectory, "build.sarif");

        CommandResult result = await consumer.RunAsync("build", "-p:ErrorLog=" + errorLog + "%2Cversion=2");

        Assert.True(result.ExitCode is 0, result.Describe());
        AssertNoDiagnostic(result, ": error ");

        using JsonDocument sarif = JsonDocument.Parse(await File.ReadAllTextAsync(errorLog, TestContext.Current.CancellationToken));
        string[] suppressedBySys0001 =
        [
            .. sarif.RootElement.GetProperty("runs").EnumerateArray()
                .SelectMany(run => run.GetProperty("results").EnumerateArray())
                .Where(r => r.GetProperty("ruleId").GetString() is "CA1515"
                    && r.TryGetProperty("suppressions", out JsonElement suppressions)
                    && suppressions.GetRawText().Contains("decision 0005", StringComparison.Ordinal))
                .Select(r => Path.GetFileName(r.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString() ?? string.Empty))
                .Order(StringComparer.Ordinal),
        ];
        Assert.Equal(["Database.cs", "GenericAssemblyFixture.cs", "SharedDefinition.cs", "SharedState.cs", "TypeofAssemblyFixture.cs", "ValueCache.cs"], suppressedBySys0001);
    }

    [Fact]
    public async Task Xunit3Consumer_PublicTypesThatAreNotCollectionDefinitionsOrFixtures_StillFailWithCa1515Async()
    {
        using Consumer consumer = package.CreateConsumer("Xunit3PublicTypesNotSuppressed");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        string[] errors =
        [
            .. result.Output.Split('\n')
                .Where(l => l.Contains(": error ", StringComparison.Ordinal))
                .Select(l => ErrorId(l) + " " + Path.GetFileName(l[..l.IndexOf('(', StringComparison.Ordinal)]))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
        Assert.Equal(["CA1515 HeldType.cs", "CA1515 HintedType.cs", "CA1515 MarkedType.cs", "CA1515 PlainType.cs"], errors);
    }

    [Fact]
    public async Task PolicyCollectionExpressionConsumer_BuildsCleanAsync()
    {
        using Consumer consumer = package.CreateConsumer("PolicyCollectionExpression");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is 0, result.Describe());
    }

    [Fact]
    public async Task PolicyExplicitArrayConsumer_FailsWithIde0300OnlyAsync()
    {
        using Consumer consumer = package.CreateConsumer("PolicyExplicitArray");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        string[] errors =
        [
            .. result.Output.Split('\n')
                .Where(l => l.Contains(": error ", StringComparison.Ordinal))
                .Select(line => ErrorId(line))
                .Distinct(StringComparer.Ordinal),
        ];
        Assert.Equal(["IDE0300"], errors);
        AssertNoDiagnostic(result, "RCS1014");
    }

    [Fact]
    public async Task InterfaceMember_WithoutAccessibilityModifier_BuildsCleanUnderIde0040AndRcs1018Async()
    {
        using Consumer consumer = package.CreateConsumer("PolicyInterfaceAccessibility");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is 0, result.Describe());
        AssertNoDiagnostic(result, "IDE0040", "RCS1018");
    }

    [Fact]
    public async Task InterfaceMember_WithAccessibilityModifier_FailsWithIde0040UnnecessaryAsync()
    {
        using Consumer consumer = package.CreateConsumer("PolicyUnnecessaryInterfaceModifier");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.Equal(["IDE0040"], ErrorIds(result));
        Assert.Contains(
            result.Output.Split('\n'),
            line => line.Contains(": error IDE0040:", StringComparison.Ordinal)
                && line.Contains("Accessibility modifiers unnecessary", StringComparison.Ordinal));
        AssertNoDiagnostic(result, "RCS1018");
    }

    [Fact]
    public async Task NonInterfaceMember_WithoutAccessibilityModifier_FailsWithIde0040RequiredAsync()
    {
        using Consumer consumer = package.CreateConsumer("PolicyMissingMemberModifier");

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.Equal(["IDE0040"], ErrorIds(result));
        Assert.Contains(
            result.Output.Split('\n'),
            line => line.Contains(": error IDE0040:", StringComparison.Ordinal)
                && line.Contains("Accessibility modifiers required", StringComparison.Ordinal));
        AssertNoDiagnostic(result, "RCS1018");
    }

    private static string[] ErrorIds(CommandResult result)
    {
        return
        [
            .. result.Output.Split('\n')
                .Where(l => l.Contains(": error ", StringComparison.Ordinal))
                .Select(line => ErrorId(line))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }

    private void AssertEveryBannedSymbolListEntryReported(CommandResult result)
    {
        string listPath = Path.Combine(package.RepositoryRoot, "src", "Sy11a.Analyzers", "buildTransitive", "BannedSymbols.Sy11a.TestProjects.txt");
        string[] entries =
        [
            .. File.ReadAllLines(listPath).Where(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal)),
        ];
        Assert.Equal(14, entries.Length);

        string[] reported =
        [
            .. result.Output.Split('\n').Where(l => l.Contains(": error RS0030:", StringComparison.Ordinal)),
        ];
        foreach (string entry in entries)
        {
            int separator = entry.IndexOf(';', StringComparison.Ordinal);
            string symbol = entry[2..separator];
            string message = entry[(separator + 1)..];
            Assert.True(
                reported.Any(l => l.Contains($"'{symbol}'", StringComparison.Ordinal) && l.Contains(message, StringComparison.Ordinal)),
                $"no RS0030 for '{symbol}' with message '{message}':{Environment.NewLine}{result.Describe()}");
        }
    }

    internal static string ErrorId(string line)
    {
        int start = line.IndexOf(": error ", StringComparison.Ordinal) + ": error ".Length;
        return line[start..line.IndexOf(':', start, StringComparison.Ordinal)];
    }

    // Builds the consumer and asserts the build failed with an RS0030 error on Usage.cs whose message holds every part.
    private async Task<CommandResult> BuildFailingWithRs0030InUsageAsync(string consumerName, params string[] messageParts)
    {
        using Consumer consumer = package.CreateConsumer(consumerName);

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.Contains(
            result.Output.Split('\n'),
            line => line.Contains("Usage.cs", StringComparison.Ordinal)
                && line.Contains(": error RS0030:", StringComparison.Ordinal)
                && messageParts.All(part => line.Contains(part, StringComparison.Ordinal)));
        return result;
    }

    private static void AssertNoOtherErrors(CommandResult result, bool vstestShape = false)
    {
        // A VSTest-style fixture (IsTestProject without xunit.v3) is off the canonical shape on purpose: SYT0003 is the
        // one other error it must carry, and it must carry it, with SYT0009 (it references no coverlet.MTP either).
        if (vstestShape)
        {
            TierBuilds.AssertFailedWith(result, "SYT0003");
            TierBuilds.AssertFailedWith(result, "SYT0009");
        }

        string[] others =
        [
            .. result.Output.Split('\n').Where(l => l.Contains(": error ", StringComparison.Ordinal)
                && !l.Contains(": error RS0030:", StringComparison.Ordinal)
                && !(vstestShape && (l.Contains(": error SYT0003:", StringComparison.Ordinal) || l.Contains(": error SYT0009:", StringComparison.Ordinal)))),
        ];
        Assert.True(others.Length is 0, "unexpected errors besides RS0030:" + Environment.NewLine + string.Join(Environment.NewLine, others));
    }

    // Another patch of the audited SDK's feature band: 11.0.199 for 11.0.100, 11.0.198 for 11.0.199.
    private static string OtherPatchOfTheAuditedBand(string audited)
    {
        Version version = Version.Parse(audited);
        int patch = version.Build % 100 is 99 ? 98 : 99;
        return string.Create(CultureInfo.InvariantCulture, $"{version.Major}.{version.Minor}.{(version.Build / 100 * 100) + patch}");
    }

    private string ReadAuditedSdkVersion()
    {
        using JsonDocument globalJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(package.RepositoryRoot, "global.json")));
        return globalJson.RootElement.GetProperty("sdk").GetProperty("version").GetString()!;
    }

    private static List<string> ReadFullPaths(JsonElement root, string itemType)
    {
        return
        [
            .. root.GetProperty("Items").GetProperty(itemType)
                .EnumerateArray()
                .Select(i => i.GetProperty("FullPath").GetString()!),
        ];
    }

    private static void AssertNoDiagnostic(CommandResult result, params string[] ids)
    {
        foreach (string id in ids)
        {
            Assert.False(result.Output.Contains(id, StringComparison.Ordinal), $"{id} unexpectedly reported:{Environment.NewLine}{result.Describe()}");
        }
    }

    [Fact]
    public async Task Consumer_KeepsItsOwnWarningsAsErrorsAlongsideThePackageOnesAsync()
    {
        using Consumer consumer = package.CreateConsumer("ConsumerWarningsAsErrors");
        CommandResult restore = await consumer.RunAsync("restore");
        Assert.True(restore.ExitCode is 0, restore.Describe());

        CommandResult result = await consumer.RunAsync("msbuild", "-getProperty:WarningsAsErrors,TreatWarningsAsErrors"); // a single property would print as plain text, not JSON
        Assert.True(result.ExitCode is 0, result.Describe());

        using JsonDocument json = JsonDocument.Parse(result.Output);
        string[] warningsAsErrors = json.RootElement.GetProperty("Properties").GetProperty("WarningsAsErrors").GetString()!.Split(';');
        Assert.Contains("CS0168", warningsAsErrors, StringComparer.Ordinal);
        Assert.Contains("CS8032", warningsAsErrors, StringComparer.Ordinal);
        Assert.Contains("CS9057", warningsAsErrors, StringComparer.Ordinal);
        Assert.Contains("AD0001", warningsAsErrors, StringComparer.Ordinal);
    }

    // SY-SDK limits consumers to the audited SDK band, whose compiler is Roslyn 5.0; a Microsoft.CodeAnalysis
    // reference above 5.0.0.0 would not load there.
    [Fact]
    public void Nupkg_AnalyzerAssembliesReferenceRoslynFivePointZeroOnly()
    {
        Version expected = new(5, 0, 0, 0);
        using ZipArchive archive = ZipFile.OpenRead(package.PackagePath);
        List<ZipArchiveEntry> ours =
        [
            .. archive.Entries.Where(e =>
                e.FullName.StartsWith("analyzers/dotnet/cs/", StringComparison.Ordinal)
                && e.FullName.EndsWith(".dll", StringComparison.Ordinal)
                && Path.GetFileName(e.FullName).StartsWith("Sy11a.", StringComparison.Ordinal)),
        ];
        string[] names = [.. ours.Select(e => Path.GetFileName(e.FullName))];
        Assert.Contains("Sy11a.Analyzers.Policy.dll", names, StringComparer.Ordinal);
        Assert.Contains("Sy11a.Analyzers.TestGate.dll", names, StringComparer.Ordinal);
        Assert.Contains("Sy11a.Analyzers.Suppressors.dll", names, StringComparer.Ordinal);
        Assert.Contains("Sy11a.Analyzers.Architecture.dll", names, StringComparer.Ordinal);
        Assert.Contains("Sy11a.Metrics.dll", names, StringComparer.Ordinal);
        foreach (ZipArchiveEntry entry in ours)
        {
            using MemoryStream bytes = new();
            using (Stream stream = entry.Open())
            {
                stream.CopyTo(bytes);
            }

            using PEReader peReader = new(new MemoryStream(bytes.ToArray()));
            MetadataReader reader = peReader.GetMetadataReader();
            List<(string Name, Version Version)> roslynReferences =
            [
                .. reader.AssemblyReferences
                    .Select(handle => reader.GetAssemblyReference(handle))
                    .Select(reference => (Name: reader.GetString(reference.Name), reference.Version))
                    .Where(reference => reference.Name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)),
            ];
            Assert.NotEmpty(roslynReferences);
            foreach ((string name, Version version) in roslynReferences)
            {
                Assert.True(version == expected, $"{entry.FullName} references {name} {version}; the analyzers must compile against {expected}");
            }
        }
    }
}
