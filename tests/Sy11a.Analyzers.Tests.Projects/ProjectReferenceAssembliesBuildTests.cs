using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Sy11a.Metrics;
using Xunit;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// The project-reference assemblies the package hands the repository boundary of SYA0104 (#686), as the consumer of the
/// packed package sees them: the value is the paths that the compiler gets as <c>/reference</c> (the reference assemblies),
/// every path is percent-encoded and round-trips through the value, and a project built outside the repository still counts through its project reference.
/// </summary>
public sealed class ProjectReferenceAssembliesBuildTests(PackageFixture package)
{
    private const string Property = "Sy11aProjectReferenceAssemblies";

    private const string EditorConfigProperty = "GeneratedMSBuildEditorConfigFile";

    private const string EditorConfigKey = "build_property.sy11aprojectreferenceassemblies";

    private static async Task<JsonElement> EvaluateAsync(Consumer consumer, string project)
    {
        CommandResult restore = await consumer.RunAsync("restore", project);
        Assert.True(restore.ExitCode is 0, restore.Describe());

        // The target that writes the generated editorconfig (the Core target only runs when the ShouldRun target says so).
        CommandResult result = await consumer.RunAsync("msbuild", project, "-t:GenerateMSBuildEditorConfigFile", $"-getProperty:{Property},{EditorConfigProperty}", "-getItem:ReferencePathWithRefAssemblies");
        Assert.True(result.ExitCode is 0, result.Describe());
        return JsonElement.Parse(result.Output);
    }

    // What the analyzer sees: the generated editorconfig, parsed by Roslyn, and the value of the property in its global section.
    private static string[] ValueOf(Consumer consumer, string project, JsonElement evaluation)
    {
        string file = evaluation.GetProperty("Properties").GetProperty(EditorConfigProperty).GetString()!;
        string path = Path.Combine(consumer.ProjectDirectory, Path.GetDirectoryName(project)!, file);
        Assert.True(File.Exists(path), "the editorconfig was not written: " + path);

        AnalyzerConfig config = AnalyzerConfig.Parse(File.ReadAllText(path), path);
        Assert.True(AnalyzerConfigSet.Create(ImmutableArray.Create(config)).GlobalConfigOptions.AnalyzerOptions.TryGetValue(EditorConfigKey, out string? value), "the editorconfig has no " + EditorConfigKey);
        return [.. RepositoryBoundary.ParseProjectReferencePaths(value) ?? []];
    }

    private static string[] ProjectReferencePaths(JsonElement evaluation)
    {
        return
        [
            .. evaluation.GetProperty("Items").GetProperty("ReferencePathWithRefAssemblies")
                .EnumerateArray()
                .Where(i => string.Equals(i.GetProperty("ReferenceSourceTarget").GetString(), "ProjectReference", StringComparison.Ordinal))
                .Select(i => i.GetProperty("FullPath").GetString()!),
        ];
    }

    // The ShapeProject consumer whose Tests project references Library, with `libraryExtra` added to Library's project file.
    private Consumer ConsumerWithALibraryReference(string libraryExtra)
    {
        Consumer consumer = package.CreateConsumer("ShapeProject");
        TierBuilds.Extend(Path.Combine(consumer.ProjectDirectory, "Tests", "Tests.csproj"), "<ItemGroup><ProjectReference Include=\"../Library/Library.csproj\" /></ItemGroup>");
        TierBuilds.Extend(Path.Combine(consumer.ProjectDirectory, "Library", "Library.csproj"), libraryExtra);
        return consumer;
    }

    // The compiler is given @(ReferencePathWithRefAssemblies): the value is its project-reference entry, the built file at
    // Library/<expectedSegments>.
    private static void AssertValueIsTheCompilerReference(Consumer consumer, JsonElement evaluation, params string[] expectedSegments)
    {
        string reference = Assert.Single(ProjectReferencePaths(evaluation));
        Assert.Equal([reference], ValueOf(consumer, "Tests/Tests.csproj", evaluation), StringComparer.Ordinal);
        Assert.Equal(Path.Combine([consumer.ProjectDirectory, "Library", .. expectedSegments]), reference, StringComparer.Ordinal);
        Assert.True(File.Exists(reference), "the reference was not built: " + reference);
    }

    [Fact]
    public async Task ProjectReference_ResolvesToTheReferenceAssembly_AndIsTheValueTheCompilerGetsAsReferenceAsync()
    {
        using Consumer consumer = ConsumerWithALibraryReference(string.Empty);

        JsonElement evaluation = await EvaluateAsync(consumer, "Tests/Tests.csproj");

        AssertValueIsTheCompilerReference(consumer, evaluation, "obj", "Debug", "net11.0", "ref", "Library.dll");
    }

    [Fact]
    public async Task ProjectReference_WithoutAReferenceAssembly_ResolvesToTheBinDllAsync()
    {
        using Consumer consumer = ConsumerWithALibraryReference("<PropertyGroup><ProduceReferenceAssembly>false</ProduceReferenceAssembly></PropertyGroup>");

        JsonElement evaluation = await EvaluateAsync(consumer, "Tests/Tests.csproj");

        AssertValueIsTheCompilerReference(consumer, evaluation, "bin", "Debug", "net11.0", "Library.dll");
    }

    // The first spelling is what the MSBuild item says, the second the path it stands for.
    [Theory]
    [InlineData("/sy11a/a#b/Lib.dll", "/sy11a/a#b/Lib.dll")]
    [InlineData("/sy11a/a%3Bb/Lib.dll", "/sy11a/a;b/Lib.dll")]
    [InlineData("/sy11a/a|b/Lib.dll", "/sy11a/a|b/Lib.dll")]
    [InlineData("/sy11a/a&#10;b/Lib.dll", "/sy11a/a\nb/Lib.dll")]
    [InlineData("/sy11a/a%2523b/Lib.dll", "/sy11a/a%23b/Lib.dll")]
    [InlineData("/sy11a/it's a dir/Lib.dll", "/sy11a/it's a dir/Lib.dll")]
    [InlineData("/sy11a/a&#x2028;b/Lib.dll", "/sy11a/a\u2028b/Lib.dll")]
    [InlineData("/sy11a/a&#x85;b/Lib.dll", "/sy11a/a\u0085b/Lib.dll")]
    [InlineData("/sy11a/a&#x2029;b/Lib.dll", "/sy11a/a\u2029b/Lib.dll")]
    [InlineData("/sy11a/a&#xD;&#xA;b/Lib.dll", "/sy11a/a\r\nb/Lib.dll")]
    [InlineData("/sy11a/Lib.dll%20", "/sy11a/Lib.dll ")]
    [InlineData("/sy11a/%20Lib.dll", "/sy11a/ Lib.dll")]
    [InlineData("/sy11a/%20lead/Lib.dll", "/sy11a/ lead/Lib.dll")]
    [InlineData("/sy11a/trail%20/Lib.dll", "/sy11a/trail /Lib.dll")]
    public async Task ProjectReferenceWhosePathHoldsSeparatorCharacters_RoundTripsThroughTheValueAsync(string itemSpelling, string expectedPath)
    {
        using Consumer consumer = package.CreateConsumer("ShapeProject");
        TierBuilds.Extend(
            Path.Combine(consumer.ProjectDirectory, "Tests", "Tests.csproj"),
            "<ItemGroup><ProjectReference Include=\"../Library/Library.csproj\" /></ItemGroup>"
            + "<Target Name=\"AddUnusualReference\" AfterTargets=\"ResolveAssemblyReferences\">"
            + $"<ItemGroup><ReferencePath Include=\"{itemSpelling}\" ReferenceSourceTarget=\"ProjectReference\" /></ItemGroup></Target>");

        JsonElement evaluation = await EvaluateAsync(consumer, "Tests/Tests.csproj");

        // The injected item reached the list the value is built from, next to the library.
        string[] references = ProjectReferencePaths(evaluation);
        Assert.Equal(2, references.Length);
        Assert.Contains(expectedPath, references, StringComparer.Ordinal);

        // Nothing is dropped, and the raw value holds none of the characters the editorconfig or the separator would cut at.
        string raw = evaluation.GetProperty("Properties").GetProperty(Property).GetString()!;
        Assert.DoesNotContain(raw, c => c is '#' or ';' or '\n' or '\r' or '\u0085' or '\u2028' or '\u2029');

        // The value is wrapped in a bar on both ends: two entries make four pieces, the outer two empty.
        Assert.Equal(4, raw.Split('|').Length);
        Assert.StartsWith("|", raw, StringComparison.Ordinal);
        Assert.EndsWith("|", raw, StringComparison.Ordinal);

        // Roslyn parses the generated editorconfig, and the parser of the analyzer gives back the exact paths.
        Assert.Equal(references.Order(StringComparer.Ordinal), ValueOf(consumer, "Tests/Tests.csproj", evaluation).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    // Builds App, whose project reference Bases writes its obj and bin to a directory beside the consumer root.
    private static async Task<(CommandResult Result, string Outside)> BuildWithLibraryOutsideAsync(Consumer consumer, string appExtra)
    {
        string consumerRoot = Directory.GetParent(consumer.ProjectDirectory)!.FullName;
        string outside = Path.Combine(Directory.GetParent(consumerRoot)!.FullName, "out-of-repository-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(
            Path.Combine(consumer.ProjectDirectory, "Bases", "Directory.Build.props"),
            "<Project><Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" />"
            + $"<PropertyGroup><BaseOutputPath>{outside}/bin/</BaseOutputPath><BaseIntermediateOutputPath>{outside}/obj/</BaseIntermediateOutputPath></PropertyGroup></Project>",
            TestContext.Current.CancellationToken);
        TierBuilds.Extend(Path.Combine(consumer.ProjectDirectory, "App", "App.csproj"), appExtra);
        CommandResult result = await consumer.RunAsync("build", "App/App.csproj");
        return (result, outside);
    }

    private static void AssertLeafReported(CommandResult result)
    {
        TierBuilds.AssertFailedWith(result, "SYA0104");
        Assert.Contains(result.Output.Split('\n'), line => line.Contains("Leaf.cs", StringComparison.Ordinal) && line.Contains(": error SYA0104:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProjectBuiltInsideTheRepository_ReportsSya0104OnTheLeafAsync()
    {
        using Consumer consumer = package.CreateConsumer("DepthOutOfRepo", architectureManifest: null);
        TierBuilds.Extend(Path.Combine(consumer.ProjectDirectory, "App", "App.csproj"), string.Empty);

        CommandResult result = await consumer.RunAsync("build", "App/App.csproj");

        AssertLeafReported(result);
    }

    [Fact]
    public async Task ProjectBuiltOutsideTheRepository_StillReportsSya0104ThroughTheValueAsync()
    {
        using Consumer consumer = package.CreateConsumer("DepthOutOfRepo", architectureManifest: null);

        (CommandResult result, string outside) = await BuildWithLibraryOutsideAsync(consumer, string.Empty);

        AssertLeafReported(result);
        Assert.True(Directory.Exists(outside), "the library was not built outside the repository");
    }

    [Fact]
    public async Task ProjectBuiltOutsideTheRepository_WithoutTheProperty_KeepsTheOldFailOpenBehaviourAsync()
    {
        using Consumer consumer = package.CreateConsumer("DepthOutOfRepo", architectureManifest: null);

        (CommandResult result, _) = await BuildWithLibraryOutsideAsync(consumer, "<ItemGroup><CompilerVisibleProperty Remove=\"Sy11aProjectReferenceAssemblies\" /></ItemGroup>");

        Assert.True(result.ExitCode is 0, result.Describe());
        Assert.DoesNotContain("SYA0104", result.Output, StringComparison.Ordinal);
    }
}
