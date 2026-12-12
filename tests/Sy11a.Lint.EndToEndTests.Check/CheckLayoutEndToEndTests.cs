using static Sy11a.Lint.EndToEndTests.CheckRepo;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// SY-LAYOUT through the real <c>check --full</c>: the layout root is the solution's directory, test projects belong under
/// tests/ and production projects outside it, unless every project that references them lives under tests/.
/// </summary>
public sealed class CheckLayoutEndToEndTests : IDisposable
{
    private const string SupportOnlyByTests = "tests/Support/Support.csproj";
    private const string SharedWithSrc = "tests/Shared/Shared.csproj";
    private const string Orphan = "tests/Orphan/Orphan.csproj";
    private const string TestsInSrc = "src/Lib.SmallTests/Lib.SmallTests.csproj";

    private readonly CheckRepo _repo;

    public CheckLayoutEndToEndTests(PackedPolicy policy) => _repo = new CheckRepo(policy);

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task FullCheck_ReportsEachMisplacedProjectAtItsProjectFileAsync()
    {
        // src/Lib and src/App (-> Lib, tests/Shared) are production in place; tests/Lib.Tests (-> Lib, tests/Support,
        // tests/Shared) is a test project in place; tests/Support is a support library only tests/ references. Misplaced:
        // tests/Shared (also referenced from src), tests/Orphan (referenced by nothing) and src/Lib.SmallTests (a tier in src).
        WriteLibrary("src/Lib/Lib.csproj", "Lib");
        WriteLibrary(SupportOnlyByTests, "Support");
        WriteLibrary(SharedWithSrc, "Shared");
        WriteLibrary(Orphan, "Orphan");
        WriteLibrary("src/App/App.csproj", "App", references: ["../Lib/Lib.csproj", "../../tests/Shared/Shared.csproj"]);
        WriteLibrary("tests/Lib.Tests/Lib.Tests.csproj", "Lib.Tests", tier: "small",
            references: ["../../src/Lib/Lib.csproj", "../Support/Support.csproj", "../Shared/Shared.csproj"]);
        WriteLibrary(TestsInSrc, "Lib.SmallTests", tier: "small", references: ["../Lib/Lib.csproj"]);
        _repo.WriteFile(
            "Layout.slnx",
            """
            <Solution>
              <Project Path="src/Lib/Lib.csproj" />
              <Project Path="src/App/App.csproj" />
              <Project Path="src/Lib.SmallTests/Lib.SmallTests.csproj" />
              <Project Path="tests/Lib.Tests/Lib.Tests.csproj" />
              <Project Path="tests/Support/Support.csproj" />
              <Project Path="tests/Shared/Shared.csproj" />
              <Project Path="tests/Orphan/Orphan.csproj" />
            </Solution>
            """);
        await _repo.CommitFixtureAsync();

        ToolRun run = await _repo.CheckCopiedAsync("Layout.slnx");

        run.AssertExit(1);
        Assert.Equal("full", Property(run.Sarif, "sy11a.mode"));
        Assert.Equal(["SY-LAYOUT", "SY-LAYOUT", "SY-LAYOUT"], SyRuleIds(run));
        AssertSingleAt(run, "SY-LAYOUT", TestsInSrc, 1, "Lib.SmallTests is a test project outside tests/; move it under tests/");
        AssertSingleAt(run, "SY-LAYOUT", SharedWithSrc, 1, ProductionInside("Shared"));
        AssertSingleAt(run, "SY-LAYOUT", Orphan, 1, ProductionInside("Orphan"));
        Assert.Equal(3, ResultsOf(run, "SY-LAYOUT").Length);
    }

    [Fact]
    public async Task FullCheckOfAProjectFile_MeasuresFromTheRepositoryRootAsync()
    {
        // A project-file target has no solution directory: the layout root is the git repository's root.
        WriteLibrary("src/Lib/Lib.csproj", "Lib");
        WriteLibrary(TestsInSrc, "Lib.SmallTests", tier: "small", references: ["../Lib/Lib.csproj"]);
        await _repo.CommitFixtureAsync();

        ToolRun run = await _repo.CheckCopiedAsync(TestsInSrc);

        run.AssertExit(1);
        Assert.Equal(["SY-LAYOUT"], SyRuleIds(run));
        AssertSingleAt(run, "SY-LAYOUT", TestsInSrc, 1, "Lib.SmallTests is a test project outside tests/; move it under tests/");
    }

    [Fact]
    public async Task FullCheck_LibraryReferencedOnlyByAProjectOutsideTheSolution_IsNotAProductionProjectUnderTestsAsync()
    {
        // tests/Lib.Tests -> tests/Support (not in the solution) -> tests/Deep: Deep is referenced by a test-tier chain only,
        // and the solution graph alone never sees Support's reference to it.
        WriteLibrary("src/Lib/Lib.csproj", "Lib");
        WriteLibrary("tests/Deep/Deep.csproj", "Deep");
        WriteLibrary(SupportOnlyByTests, "Support", references: ["../Deep/Deep.csproj"]);
        WriteLibrary("tests/Lib.Tests/Lib.Tests.csproj", "Lib.Tests", tier: "small",
            references: ["../../src/Lib/Lib.csproj", "../Support/Support.csproj"]);
        _repo.WriteFile(
            "Layout.slnx",
            """
            <Solution>
              <Project Path="src/Lib/Lib.csproj" />
              <Project Path="tests/Lib.Tests/Lib.Tests.csproj" />
            </Solution>
            """);
        await _repo.CommitFixtureAsync();

        ToolRun run = await _repo.CheckCopiedAsync("Layout.slnx");

        run.AssertExit(0);
        Assert.Empty(ResultsOf(run, "SY-LAYOUT"));
    }

    [Fact]
    public async Task FullCheck_TestTierSetByAConditionOrAPropertyFunction_IsReadFromTheEvaluatedValueAsync()
    {
        // Neither project spells the tier as a plain literal in a PropertyGroup; both still evaluate to a tier, so both are test
        // projects outside tests/.
        WriteLibrary("src/Cond/Cond.csproj", "Cond",
            tierElement: "<Sy11aTestTier Condition=\"'$(TargetFramework)' == 'net10.0'\">small</Sy11aTestTier>");
        WriteLibrary("src/Func/Func.csproj", "Func",
            tierElement: "<Sy11aTestTier>$([System.String]::Copy('small'))</Sy11aTestTier>");
        _repo.WriteFile(
            "Layout.slnx",
            """
            <Solution>
              <Project Path="src/Cond/Cond.csproj" />
              <Project Path="src/Func/Func.csproj" />
            </Solution>
            """);
        await _repo.CommitFixtureAsync();

        ToolRun run = await _repo.CheckCopiedAsync("Layout.slnx");

        run.AssertExit(1);
        Assert.Equal(["SY-LAYOUT", "SY-LAYOUT"], SyRuleIds(run));
        AssertSingleAt(run, "SY-LAYOUT", "src/Cond/Cond.csproj", 1, "Cond is a test project outside tests/; move it under tests/");
        AssertSingleAt(run, "SY-LAYOUT", "src/Func/Func.csproj", 1, "Func is a test project outside tests/; move it under tests/");
    }

    [Fact]
    public async Task FullCheckOfASolutionFilter_MeasuresFromTheParentSolutionsDirectoryAsync()
    {
        // The filter sits in filters/ and names the root solution as its parent: tests/ is the root's tests/, not filters/tests/.
        WriteLibrary("src/Lib/Lib.csproj", "Lib");
        WriteLibrary("tests/Lib.Tests/Lib.Tests.csproj", "Lib.Tests", tier: "small", references: ["../../src/Lib/Lib.csproj"]);
        WriteLibrary(TestsInSrc, "Lib.SmallTests", tier: "small", references: ["../Lib/Lib.csproj"]);
        _repo.WriteFile(
            "Layout.slnx",
            """
            <Solution>
              <Project Path="src/Lib/Lib.csproj" />
              <Project Path="src/Lib.SmallTests/Lib.SmallTests.csproj" />
              <Project Path="tests/Lib.Tests/Lib.Tests.csproj" />
            </Solution>
            """);
        _repo.WriteFile(
            "filters/Lib.slnf",
            """
            {
              "solution": {
                "path": "../Layout.slnx",
                "projects": [
                  "src/Lib/Lib.csproj",
                  "src/Lib.SmallTests/Lib.SmallTests.csproj",
                  "tests/Lib.Tests/Lib.Tests.csproj"
                ]
              }
            }
            """);
        await _repo.CommitFixtureAsync();

        ToolRun run = await _repo.CheckCopiedAsync("filters/Lib.slnf");

        run.AssertExit(1);
        Assert.Equal(["SY-LAYOUT"], SyRuleIds(run));
        AssertSingleAt(run, "SY-LAYOUT", TestsInSrc, 1, "Lib.SmallTests is a test project outside tests/; move it under tests/");
    }

    private static string ProductionInside(string project) =>
        $"{project} is a production project under tests/; move it out of tests/ (only a library referenced by test projects alone may live there)";

    // A project with one public static class (clean under the policy: the root namespace avoids keyword names such as Lib
    // or Shared, CA1716, and the namespace matches it, IDE0130), an optional test tier and project references.
    private void WriteLibrary(string projectPath, string name, string? tier = null, string? tierElement = null, params string[] references)
    {
        string identifier = name.Replace(".", string.Empty, StringComparison.Ordinal);
        string? tierProperty = tierElement;
        if (tierProperty is null && tier is not null)
        {
            tierProperty = $"<Sy11aTestTier>{tier}</Sy11aTestTier>";
        }

        string tierLine = tierProperty is null ? string.Empty : $"\n    {tierProperty}";
        string referenceItems = string.Concat(references.Select(r => $"\n    <ProjectReference Include=\"{r}\" />"));
        _repo.WriteFile(
            projectPath,
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <RootNamespace>{identifier}Code</RootNamespace>{tierLine}
              </PropertyGroup>
              <ItemGroup>{referenceItems}
              </ItemGroup>
            </Project>
            """);
        _repo.WriteFile(
            Path.Combine(Path.GetDirectoryName(projectPath)!, identifier + "Value.cs"),
            $$"""
            using System;

            [assembly: CLSCompliant(false)]

            namespace {{identifier}}Code;

            public static class {{identifier}}Value
            {
                public static string Name() => "{{name}}";
            }
            """);
    }
}
