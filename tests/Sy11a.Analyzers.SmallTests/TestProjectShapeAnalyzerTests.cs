using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Analyzers.TestGate;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// SYT0003 to SYT0006 run in process on a <see cref="CSharpCompilation"/> with the facts the package target computes
/// written out as fixed analyzer options, without a build: the judging of the facts, case by case.
/// </summary>
public sealed class TestProjectShapeAnalyzerTests
{
    private const string CoverletMtpPinnedVersion = "10.1.0";

    private static readonly MetadataReference[] _coreReferences = [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)];

    // The canonical test project: xunit.v3 on MTP, version at the floor, one target framework, nothing referenced.
    private static Dictionary<string, string> Canonical()
    {
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["build_property.IsTestingPlatformApplication"] = "true",
            ["build_property.Sy11aShapeComputed"] = "true",
            ["build_property.Sy11aShapeHasXunit3"] = "true",
            ["build_property.Sy11aShapeXunit3Inline"] = "false",
            ["build_property.Sy11aShapeXunit3Version"] = "4.0.0",
            ["build_property.Sy11aShapeHasCoverletMtp"] = "true",
            ["build_property.Sy11aShapeCoverletMtpInline"] = "false",
            ["build_property.Sy11aShapeCoverletMtpVersion"] = CoverletMtpPinnedVersion,
            ["build_property.Sy11aShapeTargetFrameworks"] = "net10.0",
            ["build_property.Sy11aShapeReferenceTargetFrameworks"] = string.Empty,
            ["build_property.Sy11aShapeMtpProperties"] = string.Empty,
        };
    }

    private static Dictionary<string, string> Canonical(string key, string value)
    {
        Dictionary<string, string> options = Canonical();
        options["build_property." + key] = value;
        return options;
    }

    private static CSharpCompilation Compile()
    {
        return CSharpCompilation.Create(
            "Tests",
            [CSharpSyntaxTree.ParseText("public class Tests { }", cancellationToken: TestContext.Current.CancellationToken)],
            _coreReferences,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static async Task<(string Id, string Message)[]> AnalyzeAsync(Dictionary<string, string> options)
    {
        return TestGateAnalyzerHarness.IdsAndMessages(
            await TestGateAnalyzerHarness.WithOptions(Compile(), new TestProjectShapeAnalyzer(), options).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken));
    }

    private static string[] Ids((string Id, string Message)[] found) => [.. found.Select(f => f.Id)];

    [Fact]
    public async Task ProjectThatIsNotATestProject_ReportsNothingAsync()
    {
        Dictionary<string, string> options = Canonical();
        _ = options.Remove("build_property.IsTestingPlatformApplication");
        _ = options.Remove("build_property.Sy11aShapeComputed");

        Assert.Empty(await AnalyzeAsync(options));
    }

    [Fact]
    public async Task TestProjectWithoutTheComputedMarker_IsOneSyt0003AndNothingElseAsync()
    {
        Dictionary<string, string> options = new(StringComparer.Ordinal) { ["build_property.IsTestProject"] = "true" };

        (string id, string message) = Assert.Single(await AnalyzeAsync(options));

        Assert.Equal("SYT0003", id);
        Assert.Contains("shape facts were not computed", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CanonicalTestProject_ReportsNothingAsync() => Assert.Empty(await AnalyzeAsync(Canonical()));

    [Fact]
    public async Task TestProjectWithoutXunit3_IsSyt0003AndNoVersionDiagnosticAsync()
    {
        (string id, string message) = Assert.Single(await AnalyzeAsync(Canonical("Sy11aShapeHasXunit3", "false")));

        Assert.Equal("SYT0003", id);
        Assert.Contains("no direct PackageReference to xunit.v3", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("")]
    [InlineData("TRUEISH")]
    public async Task TestProjectNotOnMtp_IsSyt0003Async(string flag)
    {
        Dictionary<string, string> options = Canonical("IsTestingPlatformApplication", flag);
        options["build_property.IsTestProject"] = "true";

        (string id, string message) = Assert.Single(await AnalyzeAsync(options));

        Assert.Equal("SYT0003", id);
        Assert.Contains("IsTestingPlatformApplication is not true", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestProjectWithoutXunit3AndNotOnMtp_IsOneSyt0003NamingBothAsync()
    {
        Dictionary<string, string> options = Canonical("Sy11aShapeHasXunit3", "false");
        options["build_property.IsTestingPlatformApplication"] = "false";
        options["build_property.IsTestProject"] = "true";

        (string id, string message) = Assert.Single(await AnalyzeAsync(options));

        Assert.Equal("SYT0003", id);
        Assert.Contains("no direct PackageReference to xunit.v3", message, StringComparison.Ordinal);
        Assert.Contains("IsTestingPlatformApplication is not true", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("3.2.0", true)]
    [InlineData("3.9.9", true)]
    [InlineData("4.0.0", false)]
    [InlineData("4.0.1", false)]
    [InlineData("[4.0.1]", false)]
    [InlineData("[4.0.1,5.0)", false)]
    [InlineData(TestProjectShapeAnalyzer.SupportedXunitMajorVersion, false)]
    [InlineData("[3.2.0]", true)]
    [InlineData("4.0.0-pre", true)]
    [InlineData("4.0.1-pre", false)]
    [InlineData("4.*", true)]
    [InlineData("*", true)]
    [InlineData("", true)]
    [InlineData("garbage", true)]
    [InlineData("4.0.0.", true)]
    [InlineData("04.0.0", true)]
    public async Task Xunit3Version_IsSyt0004OnlyWhenBelowTheFloorOrUnreadableAsync(string version, bool reported)
    {
        (string Id, string Message)[] found = await AnalyzeAsync(Canonical("Sy11aShapeXunit3Version", version));

        if (reported)
        {
            (string id, _) = Assert.Single(found);
            Assert.Equal("SYT0004", id);
        }
        else
        {
            Assert.Empty(found);
        }
    }

    [Fact]
    public async Task Xunit3VersionBelowTheFloor_NamesTheVersionAndTheFloorAsync()
    {
        (_, string message) = Assert.Single(await AnalyzeAsync(Canonical("Sy11aShapeXunit3Version", "3.2.0")));

        Assert.Contains("'3.2.0'", message, StringComparison.Ordinal);
        Assert.Contains("policy floor 4.0.0", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Xunit3VersionSetInlineAtAnAcceptableVersion_IsOneSyt0004Async()
    {
        (string id, string message) = Assert.Single(await AnalyzeAsync(Canonical("Sy11aShapeXunit3Inline", "true")));

        Assert.Equal("SYT0004", id);
        Assert.Contains("set inline", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Xunit3VersionSetInlineAndBelowTheFloor_AreTwoSyt0004Async()
    {
        Dictionary<string, string> options = Canonical("Sy11aShapeXunit3Inline", "true");
        options["build_property.Sy11aShapeXunit3Version"] = "3.2.0";

        (string Id, string Message)[] found = await AnalyzeAsync(options);

        Assert.Equal(["SYT0004", "SYT0004"], Ids(found));
        Assert.Contains(found, f => f.Message.Contains("set inline", StringComparison.Ordinal));
        Assert.Contains(found, f => f.Message.Contains("below the policy floor", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("net10.0", "Lib=net10.0", false)]
    [InlineData("net8.0,net10.0", "Lib=net10.0,net8.0", false)]
    [InlineData("net10.0,net10.0", "Lib=net10.0", false)]
    [InlineData("NET10.0", "Lib=net10.0", false)]
    [InlineData("net10.0", "Lib=net9.0", true)]
    [InlineData("net10.0", "Lib=net10.0,net9.0", true)]
    [InlineData("net8.0,net10.0", "Lib=net10.0", true)]
    [InlineData("net10.0", "Lib=netstandard2.0", false)]
    [InlineData("net10.0", "Lib=netstandard2.0,netstandard2.1", false)]
    [InlineData("net10.0", "Lib=netstandard2.0,net10.0", true)]
    [InlineData("net10.0", "Lib=", true)]
    public async Task ReferencedProject_IsSyt0005OnlyWhenItsTargetFrameworkSetDiffersAsync(string own, string references, bool reported)
    {
        Dictionary<string, string> options = Canonical("Sy11aShapeTargetFrameworks", own);
        options["build_property.Sy11aShapeReferenceTargetFrameworks"] = references;

        (string Id, string Message)[] found = await AnalyzeAsync(options);

        if (reported)
        {
            (string id, string message) = Assert.Single(found);
            Assert.Equal("SYT0005", id);
            Assert.Contains("referenced project 'Lib'", message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(found);
        }
    }

    [Fact]
    public async Task EveryMismatchedReference_IsItsOwnSyt0005Async()
    {
        Dictionary<string, string> options = Canonical("Sy11aShapeReferenceTargetFrameworks", "A=net9.0|B=net10.0|C=net8.0,net9.0");

        (string Id, string Message)[] found = await AnalyzeAsync(options);

        Assert.Equal(["SYT0005", "SYT0005"], Ids(found));
        Assert.Contains(found, f => f.Message.Contains("'A'", StringComparison.Ordinal));
        Assert.Contains(found, f => f.Message.Contains("'C'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EveryListedMtpProperty_IsItsOwnSyt0006Async()
    {
        string[] names = ["TestingPlatformDotnetTestSupport", "GenerateTestingPlatformEntryPoint", "IsTestingPlatformApplication"];

        (string Id, string Message)[] found = await AnalyzeAsync(Canonical("Sy11aShapeMtpProperties", string.Join(',', names)));

        Assert.Equal(["SYT0006", "SYT0006", "SYT0006"], Ids(found));
        foreach (string name in names)
        {
            _ = Assert.Single(found, f => f.Message.Contains($"'{name}'", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task MtpPropertyListedTwice_IsReportedOnceAsync()
    {
        (string id, string message) = Assert.Single(await AnalyzeAsync(Canonical("Sy11aShapeMtpProperties", "TestingPlatformShowTestsFailure,TestingPlatformShowTestsFailure")));

        Assert.Equal("SYT0006", id);
        Assert.Contains("'TestingPlatformShowTestsFailure'", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestProjectWithoutCoverletMtp_IsOneSyt0009Async()
    {
        (string id, string message) = Assert.Single(await AnalyzeAsync(Canonical("Sy11aShapeHasCoverletMtp", "false")));

        Assert.Equal("SYT0009", id);
        Assert.Contains("references no coverlet.MTP", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CoverletMtpSetInlineAtThePin_IsOneSyt0009Async()
    {
        (string id, string message) = Assert.Single(await AnalyzeAsync(Canonical("Sy11aShapeCoverletMtpInline", "true")));

        Assert.Equal("SYT0009", id);
        Assert.Contains("sets the coverlet.MTP version inline", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CoverletMtpPinnedVersion, false)]
    [InlineData("[10.1.0]", false)]
    [InlineData("10.0.0", true)]
    [InlineData("10.1.1", true)]
    [InlineData("[10.1.0,)", true)]
    [InlineData("*", true)]
    [InlineData("", true)]
    public async Task CoverletMtpVersion_IsSyt0009OnlyWhenNotThePinAsync(string version, bool reported)
    {
        (string Id, string Message)[] found = await AnalyzeAsync(Canonical("Sy11aShapeCoverletMtpVersion", version));

        if (reported)
        {
            (string id, string message) = Assert.Single(found);
            Assert.Equal("SYT0009", id);
            Assert.Contains($"coverlet.MTP is '{version}', the policy pins [10.1.0]", message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(found);
        }
    }

    [Fact]
    public async Task CoverletMtpSetInlineAndNotThePin_AreTwoSyt0009Async()
    {
        Dictionary<string, string> options = Canonical("Sy11aShapeCoverletMtpInline", "true");
        options["build_property.Sy11aShapeCoverletMtpVersion"] = "10.0.0";

        (string Id, string Message)[] found = await AnalyzeAsync(options);

        Assert.Equal(["SYT0009", "SYT0009"], Ids(found));
        Assert.Contains(found, f => f.Message.Contains("sets the coverlet.MTP version inline", StringComparison.Ordinal));
        Assert.Contains(found, f => f.Message.Contains("the policy pins [10.1.0]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TestSupportProjectWithoutCoverletMtp_ReportsNothingAsync()
    {
        // A tier but no test flag: a support project has no test run to measure.
        Dictionary<string, string> options = Canonical("Sy11aShapeHasCoverletMtp", "false");
        _ = options.Remove("build_property.IsTestingPlatformApplication");
        _ = options.Remove("build_property.Sy11aShapeComputed");
        options["build_property.Sy11aTestTier"] = "large";

        Assert.Empty(await AnalyzeAsync(options));
    }

    [Fact]
    public async Task TestProjectWithoutTheComputedMarker_IsNotSyt0009Async()
    {
        Dictionary<string, string> options = new(StringComparer.Ordinal) { ["build_property.IsTestProject"] = "true" };

        Assert.DoesNotContain("SYT0009", Ids(await AnalyzeAsync(options)), StringComparer.Ordinal);
    }
}
