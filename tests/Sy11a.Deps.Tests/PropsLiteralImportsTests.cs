using System.Text;
using Sy11a.Deps.Inputs;
using Sy11a.Gate.GitProcess;
using static Sy11a.Deps.Tests.CheckHarness;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The projects read follows the literal imports in place (issue #986): the props chain and the project's own file are
/// flattened with the files their recognized literal imports pull in, each target resolved against the importing file's own
/// directory and spliced in at the import's place, so the resolver sees the evaluation MSBuild makes. The condition the
/// flatten may splice under is the one that is provably true at the head (review r34, M1): absent, or exactly
/// <c>Exists('&lt;the path the Project attribute names&gt;')</c> — every other condition leaves the import unrecognized and
/// refused, tracked or not, and an <c>Exists</c>-same-path import of an untracked file stands for no content. A followed
/// import's content stands in its place; an import neither recognizer answers for stays an import and is refused as today.
/// MSBuild re-evaluates a followed file at every import (ruling #986, 2026-10-28), so the same file at two import places
/// is spliced twice and the last import's content wins the evaluation — while its text is read once per project walk
/// (review r34, m2), pinned here through a counting git on the PATH. A file on the current import path is a cycle of
/// imports, which MSBuild errors on, and the gate refuses it naming the import and the target. One walk per project holds
/// the follow count and the element count. Real git repositories in temp directories.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class PropsLiteralImportsTests
{
    private const string Chain = "$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Lines(params string[] lines) => string.Join('\n', lines) + "\n";

    private static string Tf(string frameworks, string name = "TargetFramework")
        => $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <{name}>{frameworks}</{name}>\n  </PropertyGroup>\n</Project>\n";

    private static string Import(string project, string? condition = null)
    {
        if (condition is null)
        {
            return $"<Import Project=\"{project}\" />";
        }

        return $"<Import Project=\"{project}\" Condition=\"{condition}\" />";
    }

    /// <summary>
    /// A project whose one property group holds the framework and whose import sits after it: the framework on line 3, the
    /// import on line 5.
    /// </summary>
    private static string ProjectWithImportAfter(string frameworks, string project, string? condition = null)
        => Lines(["<Project Sdk=\"Microsoft.NET.Sdk\">", "  <PropertyGroup>", $"    <TargetFramework>{frameworks}</TargetFramework>", "  </PropertyGroup>", $"  {Import(project, condition)}", "</Project>"]);

    /// <summary>
    /// The same project with the import before the declaration: the import on line 2, the framework on line 4.
    /// </summary>
    private static string ProjectWithImportBefore(string frameworks, string project, string? condition = null)
        => Lines(["<Project Sdk=\"Microsoft.NET.Sdk\">", $"  {Import(project, condition)}", "  <PropertyGroup>", $"    <TargetFramework>{frameworks}</TargetFramework>", "  </PropertyGroup>", "</Project>"]);

    /// <summary>
    /// A project that declares nothing and carries one import: the import on line 2.
    /// </summary>
    private static string ProjectWithOnly(string import)
        => Lines(["<Project Sdk=\"Microsoft.NET.Sdk\">", $"  {import}", "</Project>"]);

    /// <summary>
    /// A props file that declares one framework: the framework on line 3.
    /// </summary>
    private static string PropsWith(string frameworks)
        => Lines(["<Project>", "  <PropertyGroup>", $"    <TargetFramework>{frameworks}</TargetFramework>", "  </PropertyGroup>", "</Project>"]);

    private static async Task<HeadProjectsResult> ReadAsync(TempRepository repository)
    {
        HeadCommitResult read = await HeadCommit.ReadAsync(repository.WorkDirectory, "HEAD", Token);
        HeadCommit head = read.Head ?? throw new InvalidOperationException(read.Problem);
        return await HeadProjects.ReadAsync(head, [], Token);
    }

    private static (string Moniker, string Path, int Line)[] Frameworks(HeadProject project)
        => [.. project.Frameworks.Frameworks.Select(f => (f.Moniker, f.Path, f.Line))];

    private static string[] Paths(HeadProjectsResult result) => [.. result.Projects.Select(p => p.Path)];

    /// <summary>
    /// A head shaped like this repository's: the root props and targets import the analyzer files by their literal path, the
    /// analyzer props imports the generated props the build writes and the head does not carry, the analyzer project imports its
    /// sibling helper props after its declaration and the Probe project imports the analyzer props two levels up.
    /// </summary>
    // The files of a repository shaped like this repository.
    private static (string Path, string Text)[] ShapedLikeThisRepository()
    {
        return
        [
            ("Directory.Build.props", Lines(
                "<Project>",
                "  <Import Project=\"src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props\" Condition=\"'$(Sy11aSelfPolicyApplies)' == 'true'\" />",
                "  <Import Project=\"src/Sy11a.Analyzers/Sy11a.SdkHelper.props\" Condition=\"'$(Sy11aSelfPolicyApplies)' == 'true'\" />",
                "</Project>")),
            ("Directory.Build.targets", Lines(
                "<Project>",
                "  <Import Project=\"src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.targets\" Condition=\"'$(Sy11aSelfPolicyApplies)' == 'true'\" />",
                "</Project>")),
            ("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props", Lines(
                "<Project>",
                "  <Import Project=\"$(MSBuildThisFileDirectory)Sy11a.Analyzers.Generated.props\" Condition=\"Exists('$(MSBuildThisFileDirectory)Sy11a.Analyzers.Generated.props')\" />",
                "</Project>")),
            ("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.targets", "<Project />"),
            ("src/Sy11a.Analyzers/Sy11a.SdkHelper.props", "<Project />"),
            ("src/Sy11a.Analyzers/Sy11a.Analyzers.csproj", ProjectWithImportAfter("netstandard2.0", "Sy11a.SdkHelper.props")),
            ("src/Sy11a.Catalog/Probe/Probe.csproj", ProjectWithImportAfter("net10.0", "../../Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props")),
        ];
    }

    // ---- the acceptance shape: the imports this repository has

    [Fact]
    public async Task A_project_that_imports_a_tracked_sibling_props_after_its_declaration_is_declaredAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/Sy11a.Analyzers/Sy11a.Analyzers.csproj", ProjectWithImportAfter("netstandard2.0", "Sy11a.SdkHelper.props")),
            ("src/Sy11a.Analyzers/Sy11a.SdkHelper.props", "<Project />"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/Sy11a.Analyzers/Sy11a.Analyzers.csproj"], Paths(result));
        Assert.Equal([("netstandard2.0", "src/Sy11a.Analyzers/Sy11a.Analyzers.csproj", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_project_that_imports_a_tracked_props_two_levels_up_after_its_declaration_is_declaredAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/Sy11a.Catalog/Probe/Probe.csproj", ProjectWithImportAfter("net10.0", "../../Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props")),
            ("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props", "<Project />"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/Sy11a.Catalog/Probe/Probe.csproj"], Paths(result));
        Assert.Equal([("net10.0", "src/Sy11a.Catalog/Probe/Probe.csproj", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_head_shaped_like_this_repositorys_reports_no_problemAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ShapedLikeThisRepository());

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(
            ["src/Sy11a.Analyzers/Sy11a.Analyzers.csproj", "src/Sy11a.Catalog/Probe/Probe.csproj"],
            Paths(result));
    }

    [Fact]
    public async Task A_head_shaped_like_this_repositorys_exits_0_with_no_SYV_TFMAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ShapedLikeThisRepository());

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(run.Error);
        Assert.Empty(Sarif(repository).Results);
        Assert.Empty(SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    // ---- the import lands in its place: the evaluation order decides

    [Fact]
    public async Task A_literal_import_after_the_declaration_lands_in_its_place_and_its_declaration_winsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithImportAfter("net9.0", "later.props")),
            ("src/a/later.props", PropsWith("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net10.0", "src/a/later.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_literal_import_before_the_declaration_lands_in_its_place_and_the_projects_own_winsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithImportBefore("net10.0", "earlier.props")),
            ("src/a/earlier.props", PropsWith("net9.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net10.0", "src/a/a.csproj", 4)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_literal_import_of_the_props_chain_lands_in_its_place_tooAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines("<Project>", "  <Import Project=\"shared.props\" />", "</Project>")),
            ("shared.props", PropsWith("net9.0")),
            ("src/a/a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net9.0", "shared.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_literal_import_after_the_declaration_of_the_props_chain_lands_in_its_place_tooAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines(
                "<Project>",
                "  <PropertyGroup>",
                "    <TargetFramework>net9.0</TargetFramework>",
                "  </PropertyGroup>",
                "  <Import Project=\"later.props\" />",
                "</Project>")),
            ("later.props", PropsWith("net10.0")),
            ("src/a/a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net10.0", "later.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    // ---- the literal import that names no tracked file

    [Fact]
    public async Task A_conditioned_literal_import_of_a_file_the_head_does_not_carry_is_followed_emptyAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithImportAfter("net10.0", "missing.props", "Exists('missing.props')")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net10.0", "src/a/a.csproj", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task An_unconditioned_literal_import_of_a_file_the_head_does_not_carry_is_refusedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithImportAfter("net10.0", "missing.props")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:5 names missing.props, which is not a blob in the repository"],
            result.Problems);
    }

    [Fact]
    public async Task An_unconditioned_literal_import_of_the_props_chain_that_names_no_tracked_file_is_refusedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines("<Project>", "  <Import Project=\"missing.props\" />", "</Project>")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.props:2 names missing.props, which is not a blob in the repository"],
            result.Problems);
    }

    [Fact]
    public async Task A_conditioned_literal_import_of_the_props_chain_that_names_no_tracked_file_is_followed_emptyAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines("<Project>", "  <Import Project=\"missing.props\" Condition=\"Exists('missing.props')\" />", "</Project>")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net10.0", "src/a/a.csproj", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_literal_import_that_leaves_the_repository_names_no_blobAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithOnly(Import("../../../x.props"))));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:2 names ../../../x.props, which is not a blob in the repository"],
            result.Problems);
    }

    // ---- the condition the flatten may splice under (review r34, M1)

    // The under-report proof of the ruling, flipped back: the project declares net8.0 and imports, after the declaration
    // and under a property equality, a tracked props that declares net10.0. Splicing the props under the condition
    // guessed true would stand the head's answer on a guess — the build with LoadShared unset keeps net8.0 while the
    // spliced evaluation ends with the props' net10.0 — so the flatten refuses to guess: the import is one the projects
    // read does not recognize, it stays an import, and the resolver refuses it as before the flatten followed imports
    // at all. The project is NOT answered for as clean.
    [Fact]
    public async Task A_property_conditioned_literal_import_of_a_tracked_props_is_refused_not_splicedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithImportAfter("net8.0", "later.props", "'$(LoadShared)' == 'true'")),
            ("src/a/later.props", PropsWith("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:5 comes after the target framework 'net8.0' at src/a/a.csproj:3"],
            result.Problems);
    }

    // The same shape under the one condition that is provably true for the very file the import names: Exists of the
    // path the Project attribute names, spelled exactly. The head's tree carries the file, so the condition answers
    // true at the head exactly as MSBuild evaluates it, and the flatten follows the import and splices the props in at
    // its place — the effective element is the import's, and the project reads clean.
    [Fact]
    public async Task An_Exists_same_path_conditioned_literal_import_is_spliced_and_its_element_winsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithImportAfter("net8.0", "later.props", "Exists('later.props')")),
            ("src/a/later.props", PropsWith("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net10.0", "src/a/later.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    // Every other condition is a guess the flatten refuses to make, tracked target or not — an Exists of another path,
    // the same path through a different spelling, a property equality of an untracked file — so the import stays
    // unrecognized and the resolver refuses it as today.
    [Theory]
    [InlineData("Exists('other.props')", "later.props", true)]
    [InlineData("Exists('$(MSBuildThisFileDirectory)later.props')", "later.props", true)]
    [InlineData("'$(LoadShared)' == 'true'", "missing.props", false)]
    [InlineData("Exists('other.props')", "missing.props", false)]
    public async Task Any_other_condition_leaves_the_import_unrecognized_and_refusedAsync(string condition, string target, bool tracked)
    {
        List<(string Path, string Text)> files = [("src/a/a.csproj", ProjectWithImportAfter("net8.0", target, condition))];
        if (tracked)
        {
            files.Add(("src/a/later.props", PropsWith("net10.0")));
        }

        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, [.. files]);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:5 comes after the target framework 'net8.0' at src/a/a.csproj:3"],
            result.Problems);
    }

    // ---- the import's place is part of its condition (#1066, #1067)

    private static string ProjectDeclaringThen(params string[] importLines)
    {
        return Lines([
            "<Project Sdk=\"Microsoft.NET.Sdk\">",
            "  <PropertyGroup>",
            "    <TargetFramework>net8.0</TargetFramework>",
            "  </PropertyGroup>",
            .. importLines,
            "</Project>",
        ]);
    }

    private const string InvalidPlaceTail = "an element that takes no Import (MSB4067), so the gate refuses it";

    // #1066 (review #1090, M1): the import sits inside a When on a property, after the declaration. On master the
    // import carried no Condition of its own, so the flatten spliced it as unconditioned and answered the props'
    // net10.0 while a build with LoadShared unset keeps net8.0. A Choose branch takes no Import at all (MSB4067): the
    // place is invalid and refused by name, the import never spliced, the project keeping its own declaration.
    [Fact]
    public async Task An_import_inside_a_When_on_a_property_after_the_declaration_is_an_invalid_place_not_splicedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectDeclaringThen(
                "  <Choose>",
                "    <When Condition=\"'$(LoadShared)' == 'true'\">",
                "      <Import Project=\"later.props\" />",
                "    </When>",
                "  </Choose>")),
            ("src/a/later.props", PropsWith("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the Import at src/a/a.csproj:7 sits inside a When, {InvalidPlaceTail}"],
            result.Problems);
    }

    // #1067: the same shape with the condition on an ImportGroup around an import whose own Exists-same-path
    // Condition master would splice. The group and the own text fold to a conjunction, which is never provable.
    [Fact]
    public async Task An_Exists_import_inside_a_conditioned_ImportGroup_is_refused_not_splicedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectDeclaringThen(
                "  <ImportGroup Condition=\"'$(LoadShared)' == 'true'\">",
                "    <Import Project=\"later.props\" Condition=\"Exists('later.props')\" />",
                "  </ImportGroup>")),
            ("src/a/later.props", PropsWith("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:6 comes after the target framework 'net8.0' at src/a/a.csproj:3"],
            result.Problems);
    }

    // The honest stance: a conjunction import (group + own condition) standing BEFORE a plain declaration is no
    // positional refusal and is not opened - the project's own declaration is the answer and nothing is refused.
    [Fact]
    public async Task A_conjunction_import_before_a_plain_declaration_is_neither_opened_nor_refusedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", Lines(
                "<Project Sdk=\"Microsoft.NET.Sdk\">",
                "  <ImportGroup Condition=\"'$(LoadShared)' == 'true'\">",
                "    <Import Project=\"earlier.props\" Condition=\"Exists('earlier.props')\" />",
                "  </ImportGroup>",
                "  <PropertyGroup>",
                "    <TargetFramework>net8.0</TargetFramework>",
                "  </PropertyGroup>",
                "</Project>")),
            ("src/a/earlier.props", PropsWith("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net8.0", "src/a/a.csproj", 6)], Frameworks(Assert.Single(result.Projects)));
    }

    // An invalid place is refused wherever it stands: before a plain declaration too, for a file that does not
    // evaluate has no declaration to answer with.
    [Fact]
    public async Task An_import_in_a_When_before_a_plain_declaration_is_refused_tooAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", Lines(
                "<Project Sdk=\"Microsoft.NET.Sdk\">",
                "  <Choose>",
                "    <When Condition=\"'$(LoadShared)' == 'true'\">",
                "      <Import Project=\"earlier.props\" />",
                "    </When>",
                "  </Choose>",
                "  <PropertyGroup>",
                "    <TargetFramework>net8.0</TargetFramework>",
                "  </PropertyGroup>",
                "</Project>")),
            ("src/a/earlier.props", PropsWith("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the Import at src/a/a.csproj:4 sits inside a When, {InvalidPlaceTail}"],
            result.Problems);
    }

    // The sentinel is gone: a When without a Condition is no longer spliced as unconditioned, an Otherwise is no
    // longer folded to false - both are the invalid place, refused by the element's name.
    [Theory]
    [InlineData("    <When>", "    </When>", "When")]
    [InlineData("    <Otherwise>", "    </Otherwise>", "Otherwise")]
    public async Task A_literal_import_in_a_When_without_a_Condition_or_an_Otherwise_is_refusedAsync(string open, string close, string place)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectDeclaringThen(
                "  <Choose>",
                open,
                "      <Import Project=\"later.props\" />",
                close,
                "  </Choose>")),
            ("src/a/later.props", PropsWith("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the Import at src/a/a.csproj:7 sits inside a {place}, {InvalidPlaceTail}"],
            result.Problems);
    }

    [Fact]
    public async Task A_literal_import_in_a_nested_Choose_is_refusedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectDeclaringThen(
                "  <Choose>",
                "    <When Condition=\"'$(A)' == '1'\">",
                "      <Choose>",
                "        <When Condition=\"'$(B)' == '2'\">",
                "          <Import Project=\"later.props\" />",
                "        </When>",
                "      </Choose>",
                "    </When>",
                "  </Choose>")),
            ("src/a/later.props", PropsWith("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the Import at src/a/a.csproj:9 sits inside a When, {InvalidPlaceTail}"],
            result.Problems);
    }

    // N2: a plain Import under a conditioned ImportGroup after the declaration. On master the group's condition was
    // not read at all, so the import was spliced as unconditioned (FAIL on master); now the group's text is the
    // import's condition, it is not provable, and the positional refusal stands.
    [Fact]
    public async Task A_plain_import_under_a_conditioned_ImportGroup_after_the_declaration_is_refusedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectDeclaringThen(
                "  <ImportGroup Condition=\"'$(LoadShared)' == 'true'\">",
                "    <Import Project=\"later.props\" />",
                "  </ImportGroup>")),
            ("src/a/later.props", PropsWith("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:6 comes after the target framework 'net8.0' at src/a/a.csproj:3"],
            result.Problems);
    }

    // N1: an unclosed reference in the group's Condition - refused per part, never admitted by the wrapper's closing
    // parenthesis of the joined text.
    [Theory]
    [InlineData("'$(Foo' == 'x'")]
    [InlineData("$(Foo")]
    public async Task A_group_condition_with_an_unclosed_reference_is_refused_per_partAsync(string groupCondition)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectDeclaringThen(
                $"  <ImportGroup Condition=\"{groupCondition}\">",
                "    <Import Project=\"later.props\" Condition=\"Exists('later.props')\" />",
                "  </ImportGroup>")),
            ("src/a/later.props", PropsWith("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:6 comes after the target framework 'net8.0' at src/a/a.csproj:3"],
            result.Problems);
    }

    // M2: the chain idiom under a conditioned ImportGroup is no idiom (the group's text conditions it) - refused.
    [Fact]
    public async Task A_chain_idiom_under_a_conditioned_ImportGroup_is_refusedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", PropsWith("net9.0")),
            ("src/a/a.csproj", ProjectDeclaringThen(
                "  <ImportGroup Condition=\"'$(LoadShared)' == 'true'\">",
                $"    <Import Project=\"{Chain}\" />",
                "  </ImportGroup>")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:6 comes after the target framework 'net8.0' at src/a/a.csproj:3"],
            result.Problems);
    }

    // M2: a group whose Condition names TargetFramework - every literal Import in it is refused, the plain one and
    // the one with its own provable-looking Exists alike.
    [Theory]
    [InlineData("")]
    [InlineData(" Condition=\"Exists('later.props')\"")]
    public async Task A_literal_import_under_a_ImportGroup_that_names_the_framework_is_refusedAsync(string own)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectDeclaringThen(
                "  <ImportGroup Condition=\"'$(TargetFramework)' == 'net8.0'\">",
                $"    <Import Project=\"later.props\"{own} />",
                "  </ImportGroup>")),
            ("src/a/later.props", PropsWith("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:6 comes after the target framework 'net8.0' at src/a/a.csproj:3"],
            result.Problems);
    }

    [Fact]
    public async Task A_chain_idiom_in_a_When_without_a_Condition_is_refusedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", PropsWith("net9.0")),
            ("src/a/a.csproj", ProjectDeclaringThen(
                "  <Choose>",
                "    <When>",
                $"      <Import Project=\"{Chain}\" />",
                "    </When>",
                "  </Choose>")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the Import at src/a/a.csproj:7 sits inside a When, {InvalidPlaceTail}"],
            result.Problems);
    }

    // The props chain's flatten takes the same narrowed admission — the one walk state both flattens share: a
    // conditioned import the chain cannot take as true stays an import there too, and the resolver refuses it naming
    // the props file the import sits in.
    [Fact]
    public async Task A_property_conditioned_import_of_the_props_chain_is_refused_not_splicedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines(
                "<Project>",
                "  <PropertyGroup>",
                "    <TargetFramework>net9.0</TargetFramework>",
                "  </PropertyGroup>",
                "  <Import Project=\"later.props\" Condition=\"'$(LoadShared)' == 'true'\" />",
                "</Project>")),
            ("later.props", PropsWith("net10.0")),
            ("src/a/a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.props:5 comes after the target framework 'net9.0' at Directory.Build.props:3"],
            result.Problems);
    }

    // ---- the re-splice: the same file at every import place (ruling #986, 2026-10-28)

    // The proof row of the ruling: the props chain imports the shared file and the project imports it again, after its own
    // declaration. MSBuild re-evaluates the file at the second import, so the evaluation ends with the shared file's value —
    // the last import wins — and the gate's flatten answers the same: the shared file stands at the project's import place,
    // not only at the props chain's.
    [Fact]
    public async Task A_file_the_props_chain_and_the_project_both_import_is_spliced_again_at_every_import_placeAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines("<Project>", "  <Import Project=\"shared.props\" />", "</Project>")),
            ("shared.props", PropsWith("net9.0")),
            ("src/a/a.csproj", ProjectWithImportAfter("net10.0", "../../shared.props")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net9.0", "shared.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    // Two paths to one file are no cycle: the props chain names the shared file itself and names it again through the middle
    // file, and the shared file's content stands at both places — the second one after the declaration the props chain writes
    // between them, so the shared file's value is the last word. A flatten that kept one copy per file would end with the
    // declaration the props chain writes and answer net10.0.
    [Fact]
    public async Task Two_paths_to_one_file_splice_it_twice_and_refuse_noneAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines(
                "<Project>",
                "  <Import Project=\"shared.props\" />",
                "  <PropertyGroup>",
                "    <TargetFramework>net10.0</TargetFramework>",
                "  </PropertyGroup>",
                "  <Import Project=\"middle.props\" />",
                "</Project>")),
            ("shared.props", PropsWith("net9.0")),
            ("middle.props", Lines("<Project>", "  <Import Project=\"shared.props\" />", "</Project>")),
            ("src/a/a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net9.0", "shared.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    // ---- the cycle: a file on the import path

    // The props chain's file imports the second, the second imports the third, and the third names the second again: the
    // second file is on the import path, so the walk refuses the import that closes the circle — one refusal naming the
    // import's place and the target it circles back to.
    [Fact]
    public async Task A_props_that_imports_itself_through_another_props_is_one_cycle_refusalAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines("<Project>", "  <Import Project=\"b.props\" />", "</Project>")),
            ("b.props", Lines("<Project>", "  <Import Project=\"a.props\" />", "</Project>")),
            ("a.props", Lines("<Project>", "  <Import Project=\"b.props\" />", "</Project>")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at a.props:2 imports b.props, a cycle of imports MSBuild errors on, so the gate refuses it"],
            result.Problems);
    }

    // The same circle through the chain idiom: the root props imports the file below it and that file chains back to the root
    // props, which is on the import path — a cycle of imports, not a chain no directory above carries.
    [Fact]
    public async Task A_props_that_chains_back_to_the_file_it_came_from_is_one_cycle_refusalAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines("<Project>", "  <Import Project=\"sub/other.props\" />", "</Project>")),
            ("sub/other.props", Lines("<Project>", $"  <Import Project=\"{Chain}\" />", "</Project>")),
            ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["a.csproj: the Import at sub/other.props:2 imports Directory.Build.props, a cycle of imports MSBuild errors on, so the gate refuses it"],
            result.Problems);
    }

    // The project's own file: it imports the props beside it and that props imports the project back, so the project is on
    // the import path of the walk that reads the project's own file — one refusal, naming the import's place and the target.
    [Fact]
    public async Task A_project_whose_imported_props_imports_the_project_back_is_one_cycle_refusalAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithImportAfter("net10.0", "b.props")),
            ("src/a/b.props", Lines("<Project>", "  <Import Project=\"a.csproj\" />", "</Project>")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/b.props:2 imports src/a/a.csproj, a cycle of imports MSBuild errors on, so the gate refuses it"],
            result.Problems);
    }

    // The sibling-branch cycle of the ruling (review r34, n2): the project imports b and c, b imports c, and c imports
    // the project back. The walk enters the project, then b through its first import, then c through b's — and c's
    // import names the project, which the recursion's own stack still carries: one cycle refusal, naming the import's
    // place and the target it circles back to. The project's second import — the sibling branch to c, no cycle by
    // itself — is never reached, for the first problem ends the walk.
    [Fact]
    public async Task A_sibling_branch_cycle_is_one_cycle_refusalAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", Lines(
                "<Project Sdk=\"Microsoft.NET.Sdk\">",
                "  <Import Project=\"b.props\" />",
                "  <Import Project=\"c.props\" />",
                "</Project>")),
            ("src/a/b.props", Lines("<Project>", "  <Import Project=\"c.props\" />", "</Project>")),
            ("src/a/c.props", Lines("<Project>", "  <Import Project=\"a.csproj\" />", "</Project>")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/c.props:2 imports src/a/a.csproj, a cycle of imports MSBuild errors on, so the gate refuses it"],
            result.Problems);
    }

    // ---- the follow cap counts the re-splices

    [Fact]
    public async Task The_props_chain_and_the_project_count_the_follows_of_one_project_togetherAsync()
    {
        StringBuilder props = new("<Project>\n");
        for (int i = 0; i < HeadProjects.MaxFollowedImports; i++)
        {
            _ = props.Append("<Import Project=\"shared.props\" />\n");
        }

        _ = props.Append("</Project>\n");
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", props.ToString()),
            ("shared.props", "<Project />"),
            ("src/a/a.csproj", ProjectWithImportAfter("net10.0", "shared.props")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        // The one wording of the follow family, drawn from its one source (review r34, n5): the evaluated walk's
        // refusal and the flatten walks' are the same cap message, `HeadProjects.CappedImportProblem`.
        Assert.Equal(
            [$"src/a/a.csproj: {HeadProjects.CappedImportProblem("src/a/a.csproj", 5)}"],
            result.Problems);
    }

    // Two imports of one file are two takes: the props chain takes nine thousand nine hundred and ninety-nine, the project's
    // first import of the same file is the ten thousandth, and its second import is the ten thousand and first — refused,
    // though the file is one the walk already took. A count that skipped the re-splices would leave the walk at the tenth
    // thousand take and refuse nothing. The file the walk takes is a build file of the root, so its text is read once however
    // many times the walk follows it — the count is what this row is about, not the reads.
    [Fact]
    public async Task Two_imports_of_one_file_in_the_project_are_two_takes_of_the_follow_capAsync()
    {
        StringBuilder props = new("<Project>\n");
        for (int i = 0; i < HeadProjects.MaxFollowedImports - 1; i++)
        {
            _ = props.Append("<Import Project=\"Directory.Packages.props\" />\n");
        }

        _ = props.Append("</Project>\n");
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", props.ToString()),
            ("Directory.Packages.props", "<Project />"),
            ("src/a/a.csproj", Lines(
                "<Project Sdk=\"Microsoft.NET.Sdk\">",
                "  <PropertyGroup>",
                "    <TargetFramework>net10.0</TargetFramework>",
                "  </PropertyGroup>",
                "  <Import Project=\"../../Directory.Packages.props\" />",
                "  <Import Project=\"../../Directory.Packages.props\" />",
                "</Project>")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: {HeadProjects.CappedImportProblem("src/a/a.csproj", 6)}"],
            result.Problems);
    }

    // ---- the project follows the literals only

    [Fact]
    public async Task A_chain_idiom_in_the_project_stays_an_import_and_is_refused_as_beforeAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithImportAfter("net10.0", Chain)));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:5 comes after the target framework 'net10.0' at src/a/a.csproj:3"],
            result.Problems);
    }

    [Fact]
    public async Task A_followed_target_follows_a_chain_idiom_tooAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", PropsWith("net9.0")),
            ("src/a/Directory.Build.props", "<Project />"),
            ("src/helper.props", Lines("<Project>", $"  <Import Project=\"{Chain}\" />", "</Project>")),
            ("src/a/a.csproj", ProjectWithOnly(Import("../helper.props"))));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net9.0", "Directory.Build.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_literal_import_of_a_followed_target_is_followed_tooAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/deep.props", PropsWith("net9.0")),
            ("src/a/helper.props", Lines("<Project>", "  <Import Project=\"deep.props\" />", "</Project>")),
            ("src/a/a.csproj", ProjectWithOnly(Import("helper.props"))));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net9.0", "src/a/deep.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task An_unfollowed_import_beside_a_followed_one_is_the_one_namedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/tracked.props", "<Project />"),
            ("src/a/a.csproj", Lines(
                "<Project Sdk=\"Microsoft.NET.Sdk\">",
                "  <PropertyGroup>",
                "    <TargetFramework>net10.0</TargetFramework>",
                "  </PropertyGroup>",
                "  <Import Project=\"tracked.props\" />",
                "  <Import Project=\"$(SomeProperty)unknown.props\" />",
                "</Project>")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:6 comes after the target framework 'net10.0' at src/a/a.csproj:3"],
            result.Problems);
    }

    // ---- the imports the recognizer does not answer for stay refused

    [Theory]
    [InlineData("x*.props")]
    [InlineData("*.props")]
    [InlineData("x?.props")]
    [InlineData("$(SomeProperty)x.props")]
    [InlineData("$([System.IO.Path]::Combine('x.props'))")]
    [InlineData("/abs/x.props")]
    [InlineData("C:/x.props")]
    [InlineData("sub\\x.props")]
    [InlineData("a:b.props")]
    [InlineData("x.props.")]
    [InlineData("x.props ")]
    public async Task An_import_the_recognizer_does_not_answer_for_is_refused_as_it_wasAsync(string project)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithOnly(Import(project))));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: no target framework is declared; the Import at src/a/a.csproj:2 may bring one"],
            result.Problems);
    }

    [Theory]
    [InlineData("'$(TargetFramework)' == 'net10.0'")]
    [InlineData("'$(CustomAfterMicrosoftCommonTargets)' == 'x'")]
    public async Task An_import_whose_condition_names_the_framework_or_a_watched_property_is_refused_as_it_wasAsync(string condition)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithOnly(Import("x.props", condition))));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: no target framework is declared; the Import at src/a/a.csproj:2 may bring one"],
            result.Problems);
    }

    [Fact]
    public async Task An_import_that_carries_an_Sdk_attribute_is_refused_as_it_wasAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithOnly("<Import Sdk=\"Microsoft.NET.Sdk\" Project=\"x.props\" />")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: no target framework is declared; the Import at src/a/a.csproj:2 may bring one"],
            result.Problems);
    }

    [Fact]
    public async Task An_import_of_the_props_chain_the_recognizer_does_not_answer_for_is_refused_as_it_wasAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines("<Project>", "  <Import Project=\"x*.props\" />", "</Project>")),
            ("src/a/a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: no target framework is declared; the Import at Directory.Build.props:2 may bring one"],
            result.Problems);
    }

    [Fact]
    public async Task An_unfollowed_import_after_the_projects_own_value_is_a_problem_with_the_imports_lineAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithImportAfter("net10.0", "$(SomeProperty)x.props")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:5 comes after the target framework 'net10.0' at src/a/a.csproj:3"],
            result.Problems);
    }

    [Fact]
    public async Task An_unfollowed_import_after_the_value_of_the_props_chain_is_a_problem_with_the_imports_lineAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines(
                "<Project>",
                "  <PropertyGroup>",
                "    <TargetFramework>net9.0</TargetFramework>",
                "  </PropertyGroup>",
                "  <Import Project=\"$(SomeProperty)x.props\" />",
                "</Project>")),
            ("src/a/a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.props:5 comes after the target framework 'net9.0' at Directory.Build.props:3"],
            result.Problems);
    }

    // ---- the rank judgement: the import may change what the spliced content declared

    [Fact]
    public async Task An_unfollowed_import_after_a_spliced_props_element_is_refusedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines("<Project>", "  <Import Project=\"shared.props\" />", "</Project>")),
            ("shared.props", PropsWith("net9.0")),
            ("src/a/a.csproj", ProjectWithOnly(Import("$(SomeProperty)unknown.props"))));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:2 is evaluated after the TargetFramework 'net9.0' that shared.props:3 declares and may change it"],
            result.Problems);
    }

    // ---- the walk reads each followed file once (review r34, m2)

    // The re-SPLICE stands — only the re-READ goes: the follow cap counts every take, and the text of the file a walk
    // takes is read once per project walk however many import places splice it. The outcome cannot show this, for the
    // count is a cost, so the seam is the git the reads go through: a wrapper on the PATH that counts the blob reads of
    // the one followed file and delegates everything to the real git, planted outside the work tree so the gate's own
    // PATH rules let it be searched. The head is resolved before the wrapper enters the PATH, so the count covers the
    // projects walk alone.
    private static async Task<(string Bin, string Counter)> PlantGitThatCountsTheBlobAsync(TempRepository repository, string blob)
    {
        string? realGit = GitExecutable.Resolve(repository.WorkDirectory);
        Assert.NotNull(realGit);
        string bin = repository.CreateSideDirectory("bin");
        string counter = Path.Combine(bin, "blob-reads");
        string fake = Path.Combine(bin, "git");
        // The gate reads the head blobs through one `git cat-file --batch`, so a read is a REQUEST on its stdin: the
        // wrapper reads the batch's stdin line by line, appends one line to the counter AS EACH request arrives when it
        // is the followed blob's oid, and only then passes the line on to the real git, so the count is visible while
        // the batch runs. The counter exists, empty, from the start.
        // A single `cat-file blob <oid>` argument (the one-process-per-blob read) counts as one read too.
        await File.WriteAllTextAsync(counter, string.Empty, Token);
        await File.WriteAllTextAsync(
            fake,
            "#!/bin/sh\n" +
            "case \" $* \" in\n" +
            "  *\" cat-file --batch\"*)\n" +
            "    while IFS= read -r line; do\n" +
            "      if [ \"$line\" = '" + blob + "' ]; then printf '%s\\n' \"$line\" >> '" + counter + "'; fi\n" +
            "      printf '%s\\n' \"$line\"\n" +
            "    done | '" + realGit + "' \"$@\"\n" +
            "    exit $?;;\n" +
            "  *\" cat-file blob " + blob + " \"*) printf '" + blob + "\\n' >> '" + counter + "';;\n" +
            "esac\n" +
            "exec '" + realGit + "' \"$@\"\n",
            Token);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return (bin, counter);
    }

    private static async Task<(HeadProjectsResult Result, int Reads)> ReadCountingBlobReadsAsync(TempRepository repository, string bin, string counter, int expected)
    {
        HeadCommitResult read = await HeadCommit.ReadAsync(repository.WorkDirectory, "HEAD", Token);
        HeadCommit head = read.Head ?? throw new InvalidOperationException(read.Problem);
        string? savedPath = Environment.GetEnvironmentVariable("PATH");
        HeadProjectsResult result;
        try
        {
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + savedPath);
            OwnershipReadSeam.SetRootOwned();
            result = await HeadProjects.ReadAsync(head, [], Token);
        }
        finally
        {
            OwnershipReadSeam.Reset();
            Environment.SetEnvironmentVariable("PATH", savedPath);
        }

        // The count is recorded as each request arrives, so it is already there; the bounded wait covers only the
        // wrapper's last append racing the read. It waits for the expected count, then the exact count is asserted.
        int reads;
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            reads = (await File.ReadAllLinesAsync(counter, Token)).Length;
            if (reads >= expected || DateTime.UtcNow >= deadline)
            {
                break;
            }

            await Task.Delay(25, Token);
        }

        return (result, reads);
    }

    // The props chain splices the shared file at three import places and the project's own flatten splices it again:
    // four takes of the follow cap, and one read of the file's text — the walk's own cache in front of the blob cache,
    // for `shared.props` is no shared name, so nothing else would hold it. A walk without the cache would read the
    // blob four times.
    [Fact]
    public async Task One_projects_walk_reads_a_followed_file_once_however_often_it_splices_itAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the counting git is a POSIX shell script");
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines(
                "<Project>",
                "  <Import Project=\"shared.props\" />",
                "  <Import Project=\"shared.props\" />",
                "  <Import Project=\"shared.props\" />",
                "</Project>")),
            ("shared.props", PropsWith("net9.0")),
            ("src/a/a.csproj", ProjectWithImportAfter("net10.0", "../../shared.props")));
        string blob = (await GitCli.RunAsync(repository.WorkDirectory, Token, "rev-parse", "HEAD:shared.props")).Trim();
        (string bin, string counter) = await PlantGitThatCountsTheBlobAsync(repository, blob);

        (HeadProjectsResult result, int reads) = await ReadCountingBlobReadsAsync(repository, bin, counter, 1);

        Assert.Empty(result.Problems);
        Assert.Equal([("net9.0", "shared.props", 3)], Frameworks(Assert.Single(result.Projects)));
        Assert.Equal(1, reads);
    }

    // The cache is the walk's own, not the run's: the same shared file under two projects' feet is read once per
    // project walk — the second walk's cache is fresh — so a head of two projects reads the blob twice, and a run-wide
    // cache would read it once.
    [Fact]
    public async Task Two_projects_walks_each_read_the_followed_file_onceAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the counting git is a POSIX shell script");
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Lines("<Project>", "  <Import Project=\"shared.props\" />", "</Project>")),
            ("shared.props", PropsWith("net9.0")),
            ("src/a/a.csproj", ProjectWithImportAfter("net10.0", "../../shared.props")),
            ("src/b/b.csproj", ProjectWithImportAfter("net10.0", "../../shared.props")));
        string blob = (await GitCli.RunAsync(repository.WorkDirectory, Token, "rev-parse", "HEAD:shared.props")).Trim();
        (string bin, string counter) = await PlantGitThatCountsTheBlobAsync(repository, blob);

        (HeadProjectsResult result, int reads) = await ReadCountingBlobReadsAsync(repository, bin, counter, 2);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
        Assert.Equal(2, reads);
    }
}
