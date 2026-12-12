using Xunit;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// SYT0003 to SYT0006 (R-010 to R-013) as the consumer of the packed package sees them: the package target computes the
/// facts of a real project and the analyzer judges them. The fixture has a <c>Tests</c> project on the canonical shape
/// (xunit.v3 on Microsoft.Testing.Platform, versions from <c>Directory.Packages.props</c>) and a <c>Library</c> project.
/// </summary>
public sealed class TestProjectShapeBuildTests(PackageFixture package)
{
    private const string Fixture = "ShapeProject";

    private async Task<CommandResult> BuildAsync(string testsExtra, string libraryExtra = "", string? directoryBuildProps = null)
    {
        using Consumer consumer = package.CreateConsumer(Fixture);
        TierBuilds.Extend(Path.Combine(consumer.ProjectDirectory, "Tests", "Tests.csproj"), testsExtra);
        TierBuilds.Extend(Path.Combine(consumer.ProjectDirectory, "Library", "Library.csproj"), libraryExtra);
        if (directoryBuildProps is not null)
        {
            // The nearest Directory.Build.props wins, so it imports the one of the consumer environment above it.
            await File.WriteAllTextAsync(
                Path.Combine(consumer.ProjectDirectory, "Directory.Build.props"),
                "<Project><Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" />"
                + $"<PropertyGroup>{directoryBuildProps}</PropertyGroup></Project>",
                TestContext.Current.CancellationToken);
        }

        return await consumer.RunAsync("build", "Tests/Tests.csproj");
    }

    // The distinct messages of one diagnostic: MSBuild prints an error once while building and once in the summary.
    private static string[] Messages(CommandResult result, string id)
    {
        string marker = $": error {id}:";
        return
        [
            .. result.Output.Split('\n')
                .Where(l => l.Contains(marker, StringComparison.Ordinal))
                .Select(l => l[(l.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..].Trim())
                .Distinct(StringComparer.Ordinal),
        ];
    }

    private static void AssertNoShapeErrors(CommandResult result)
    {
        Assert.True(result.ExitCode is 0, result.Describe());
        foreach (string id in new[] { "SYT0003", "SYT0004", "SYT0005", "SYT0006" })
        {
            Assert.DoesNotContain(id, result.Output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task CanonicalXunit3TestProject_BuildsCleanOfSyt0003ToSyt0006Async()
    {
        CommandResult result = await BuildAsync(string.Empty);

        AssertNoShapeErrors(result);
    }

    [Fact]
    public async Task Xunit3VersionSetInline_FailsWithSyt0004Async()
    {
        // VersionOverride is the inline form that central package management still allows.
        CommandResult result = await BuildAsync("<ItemGroup><PackageReference Update=\"xunit.v3\" VersionOverride=\"$(Xunit3Version)\" /></ItemGroup>");

        TierBuilds.AssertFailedWith(result, "SYT0004");
        string message = Assert.Single(Messages(result, "SYT0004"));
        Assert.Contains("set inline", message, StringComparison.Ordinal);
        Assert.Empty(Messages(result, "SYT0003"));
    }

    [Fact]
    public async Task TestProjectWithoutCoverletMtp_FailsWithSyt0009Async()
    {
        CommandResult result = await BuildAsync("<ItemGroup><PackageReference Remove=\"coverlet.MTP\" /></ItemGroup>");

        TierBuilds.AssertFailedWith(result, "SYT0009");
        string message = Assert.Single(Messages(result, "SYT0009"));
        Assert.Contains("references no coverlet.MTP", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestProjectWithCoverletMtpAtThePin_BuildsCleanOfSyt0009Async()
    {
        CommandResult result = await BuildAsync(string.Empty);

        Assert.True(result.ExitCode is 0, result.Describe());
        Assert.DoesNotContain("SYT0009", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MtpPropertiesThatXunit3Provides_FailWithOneSyt0006EachAsync()
    {
        CommandResult result = await BuildAsync(
            "<PropertyGroup><TestingPlatformDotnetTestSupport>true</TestingPlatformDotnetTestSupport></PropertyGroup>",
            directoryBuildProps: "<IsTestingPlatformApplication>true</IsTestingPlatformApplication>");

        TierBuilds.AssertFailedWith(result, "SYT0006");
        string[] messages = Messages(result, "SYT0006");
        Assert.Equal(2, messages.Length);
        _ = Assert.Single(messages, m => m.Contains("'TestingPlatformDotnetTestSupport'", StringComparison.Ordinal));
        _ = Assert.Single(messages, m => m.Contains("'IsTestingPlatformApplication'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UseMicrosoftTestingPlatformRunnerAlone_BuildsCleanOfSyt0006Async()
    {
        CommandResult result = await BuildAsync("<PropertyGroup><UseMicrosoftTestingPlatformRunner>true</UseMicrosoftTestingPlatformRunner></PropertyGroup>");

        AssertNoShapeErrors(result);
    }

    [Fact]
    public async Task TestProjectReferencingALibraryOfAnotherTargetFramework_FailsWithSyt0005Async()
    {
        // net9.0 stands in for net8.0: the net9.0 targeting pack is the one the other fixtures already build against.
        CommandResult result = await BuildAsync(
            "<ItemGroup><ProjectReference Include=\"../Library/Library.csproj\" /></ItemGroup>",
            "<PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup>");

        TierBuilds.AssertFailedWith(result, "SYT0005");
        string message = Assert.Single(Messages(result, "SYT0005"));
        Assert.Contains("targets 'net11.0'", message, StringComparison.Ordinal);
        Assert.Contains("Library", message, StringComparison.Ordinal);
        Assert.Contains("targets 'net9.0'", message, StringComparison.Ordinal);
    }

    private const string PinLiteralTest =
        """
        using Xunit;

        namespace Tests;

        public sealed class PinLiteralTests
        {
            [Fact]
            public void Pin_IsSpelledAsALiteral() => Assert.NotEmpty("10.1.0");
        }
        """;

    // A consumer of the fixture with one more source file in one of its projects.
    private static async Task<Consumer> ConsumerWithFileAsync(PackageFixture package, string project, string fileName, string content)
    {
        Consumer consumer = package.CreateConsumer(Fixture);
        TierBuilds.Extend(Path.Combine(consumer.ProjectDirectory, "Tests", "Tests.csproj"), string.Empty);
        TierBuilds.Extend(Path.Combine(consumer.ProjectDirectory, "Library", "Library.csproj"), string.Empty);
        await File.WriteAllTextAsync(Path.Combine(consumer.ProjectDirectory, project, fileName), content, TestContext.Current.CancellationToken);
        return consumer;
    }

    // SYT0010 (#1119) through a real build: the package's target hands the solution's Directory.Packages.props to the
    // analyzer, which compares the literal with the pin it reads (coverlet.MTP, [10.1.0]).
    [Fact]
    public async Task TestProjectSpellingAPinnedVersion_FailsWithSyt0010Async()
    {
        using Consumer consumer = await ConsumerWithFileAsync(package, "Tests", "PinLiteralTests.cs", PinLiteralTest);

        CommandResult result = await consumer.RunAsync("build", "Tests/Tests.csproj");

        TierBuilds.AssertFailedWith(result, "SYT0010");
        string message = Assert.Single(Messages(result, "SYT0010"));
        Assert.Contains("package 'coverlet.MTP'", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LibraryProjectSpellingAPinnedVersion_BuildsCleanOfSyt0010Async()
    {
        using Consumer consumer = await ConsumerWithFileAsync(
            package,
            "Library",
            "PinLiteral.cs",
            "namespace Library;\n\ninternal static class PinLiteral\n{\n    internal static string Version => \"10.1.0\";\n}\n");

        CommandResult result = await consumer.RunAsync("build", "Library/Library.csproj");

        Assert.DoesNotContain("SYT0010", result.Output, StringComparison.Ordinal);
    }
}
