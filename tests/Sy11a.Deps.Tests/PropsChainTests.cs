using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The props chain of one project (issue #966): the nearest <c>Directory.Build.props</c> and every file the documented
/// <c>GetPathOfFileAbove</c> idiom pulls in, flattened into one document in the chain's evaluation order. The chain's file
/// supplies what the project does not declare, its elements stand in the import's place, a condition or an import hook in the
/// chain refuses as it does in the nearest props, an import that is not the idiom is not followed, and a chain no directory above
/// carries is one problem naming the project and the import's place. Real git repositories in temp directories.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class PropsChainTests
{
    private const string PropsChain = "$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))";

    private const string TargetsChain = "$([MSBuild]::GetPathOfFileAbove('Directory.Build.targets', '$(MSBuildThisFileDirectory)../'))";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Lines(params string[] lines) => string.Join('\n', lines) + "\n";

    private static string Tf(string frameworks, string name = "TargetFramework")
        => $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <{name}>{frameworks}</{name}>\n  </PropertyGroup>\n</Project>\n";

    private static string Chain(params string[] lines)
        => Lines(["<Project>", .. lines, "</Project>"]);

    private static string Imports(string project) => $"<Import Project=\"{project}\" />";

    private static async Task<HeadProjectsResult> ReadAsync(TempRepository repository, params string[] excludeGlobs)
    {
        HeadCommitResult read = await HeadCommit.ReadAsync(repository.WorkDirectory, "HEAD", Token);
        HeadCommit head = read.Head ?? throw new InvalidOperationException(read.Problem);
        return await HeadProjects.ReadAsync(head, excludeGlobs, Token);
    }

    private static (string Moniker, string Path, int Line)[] Frameworks(HeadProject project)
        => [.. project.Frameworks.Frameworks.Select(f => (f.Moniker, f.Path, f.Line))];

    private static string[] Paths(HeadProjectsResult result) => [.. result.Projects.Select(p => p.Path)];

    // ---- the chain supplies what the project does not declare

    [Fact]
    public async Task The_props_the_chain_pulls_in_supplies_the_value_the_project_does_not_declareAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Tf("net10.0")),
            ("src/Lambda/Directory.Build.props", Chain(Imports(PropsChain))),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/Lambda/Lambda.csproj"], Paths(result));
        Assert.Equal([("net10.0", "Directory.Build.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_project_that_declares_its_own_value_overrides_the_chainAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Tf("net10.0")),
            ("src/Lambda/Directory.Build.props", Chain(Imports(PropsChain))),
            ("src/Lambda/Lambda.csproj", Tf("net9.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net9.0", "src/Lambda/Lambda.csproj", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    // ---- the evaluation order is in place

    [Fact]
    public async Task A_definition_in_the_chain_file_answers_a_reference_written_after_the_importAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Chain("<PropertyGroup>", "<Fw>net10.0</Fw>", "</PropertyGroup>")),
            ("src/Lambda/Directory.Build.props", Chain(Imports(PropsChain), "<PropertyGroup>", "<TargetFramework>$(Fw)</TargetFramework>", "</PropertyGroup>")),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net10.0", "Directory.Build.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_definition_after_the_import_does_not_answer_a_reference_before_itAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Chain("<PropertyGroup>", "<TargetFramework>$(Fw)</TargetFramework>", "</PropertyGroup>")),
            ("src/Lambda/Directory.Build.props", Chain(Imports(PropsChain), "<PropertyGroup>", "<Fw>net10.0</Fw>", "</PropertyGroup>")),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/Lambda/Lambda.csproj: the value '$(Fw)' at Directory.Build.props:3 references $(Fw), which neither file defines before the reference"],
            result.Problems);
    }

    // ---- the chain file refuses as the nearest props does

    [Fact]
    public async Task A_conditioned_value_in_the_chain_file_refuses_naming_the_chain_fileAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Chain("<PropertyGroup Condition=\"true\">", "<TargetFramework>net8.0</TargetFramework>", "</PropertyGroup>")),
            ("src/Lambda/Directory.Build.props", Chain(Imports(PropsChain))),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/Lambda/Lambda.csproj: the TargetFramework 'net8.0' at Directory.Build.props:3 carries a Condition"],
            result.Problems);
    }

    [Fact]
    public async Task A_conditioned_value_in_the_nearest_props_refuses_naming_the_nearest_propsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Chain("<PropertyGroup>", "<TargetFramework>net10.0</TargetFramework>", "</PropertyGroup>")),
            ("src/Lambda/Directory.Build.props", Chain(Imports(PropsChain), "<PropertyGroup Condition=\"true\">", "<TargetFramework>net8.0</TargetFramework>", "</PropertyGroup>")),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/Lambda/Lambda.csproj: the TargetFramework 'net8.0' at src/Lambda/Directory.Build.props:4 carries a Condition"],
            result.Problems);
    }

    [Fact]
    public async Task An_import_hook_in_the_chain_file_refuses_naming_the_chain_fileAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Chain("<PropertyGroup>", "<ImportDirectoryBuildProps>false</ImportDirectoryBuildProps>", "</PropertyGroup>")),
            ("src/Lambda/Directory.Build.props", Chain(Imports(PropsChain))),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/Lambda/Lambda.csproj: sets ImportDirectoryBuildProps 'false' at Directory.Build.props:3, which changes the build files MSBuild imports"],
            result.Problems);
    }

    // ---- a chain no directory above carries

    [Fact]
    public async Task A_chain_no_directory_above_carries_is_one_problem_naming_the_project_and_the_importAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Chain(Imports(PropsChain))),
            ("a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["a.csproj: the Import at Directory.Build.props:2 chains to Directory.Build.props, which no directory above carries"],
            result.Problems);
    }

    [Fact]
    public async Task A_chain_file_that_will_not_read_is_a_problem_naming_the_fileAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", "<!DOCTYPE Project><Project/>"),
            ("src/Lambda/Directory.Build.props", Chain(Imports(PropsChain))),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(["Directory.Build.props: a DTD is not read"], result.Problems);
    }

    // ---- an import that is not the idiom is not followed

    [Fact]
    public async Task An_import_in_the_chain_file_that_is_not_the_idiom_still_refusesAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Chain("<PropertyGroup>", "<TargetFramework>net10.0</TargetFramework>", "</PropertyGroup>", "<Import Project=\"other.props\" />")),
            ("src/Lambda/Directory.Build.props", Chain(Imports(PropsChain))),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/Lambda/Lambda.csproj: the Import at Directory.Build.props:5 names other.props, which is not a blob in the repository"],
            result.Problems);
    }

    [Fact]
    public async Task A_near_miss_idiom_in_the_chain_file_is_not_followed_eitherAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Chain("<PropertyGroup>", "<TargetFramework>net10.0</TargetFramework>", "</PropertyGroup>")),
            ("src/Lambda/Directory.Build.props", Chain(Imports("$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)'))"))),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/Lambda/Lambda.csproj: no target framework is declared; the Import at src/Lambda/Directory.Build.props:2 may bring one"],
            result.Problems);
    }

    // The idiom that carries an Sdk attribute is not the chain either (review r34, n4): whatever its Project names, the
    // recognizer answers null, so the flatten leaves the import as it stands and the resolver refuses it as today — the
    // SDK's own props and targets are imports the gate does not open.
    [Fact]
    public async Task An_idiom_that_carries_an_Sdk_attribute_is_not_followed_eitherAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Chain($"<Import Sdk=\"Microsoft.NET.Sdk\" Project=\"{PropsChain}\" />")),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/Lambda/Lambda.csproj: no target framework is declared; the Import at Directory.Build.props:2 may bring one"],
            result.Problems);
    }

    // The entity-encoded idiom (#976, review r21): `&apos;` decodes to the single quote the recognizer reads, so the chain is
    // followed whichever way the file spells its quotes.
    [Theory]
    [InlineData("&apos;")]
    [InlineData("&#39;")]
    [InlineData("&#x27;")]
    public async Task An_entity_encoded_idiom_is_followed_like_the_literal_oneAsync(string quote)
    {
        string idiom = $"$([MSBuild]::GetPathOfFileAbove({quote}Directory.Build.props{quote}, {quote}$(MSBuildThisFileDirectory)../{quote}))";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Tf("net10.0")),
            ("src/Lambda/Directory.Build.props", Chain(Imports(idiom))),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net10.0", "Directory.Build.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task An_entity_encoded_idiom_no_directory_above_carries_is_the_same_one_problemAsync()
    {
        const string idiom = "$([MSBuild]::GetPathOfFileAbove(&apos;Directory.Build.props&apos;, &apos;$(MSBuildThisFileDirectory)../&apos;))";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Chain(Imports(idiom))),
            ("a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["a.csproj: the Import at Directory.Build.props:2 chains to Directory.Build.props, which no directory above carries"],
            result.Problems);
    }

    // The over-follow edges (#976, review r21): an idiom nested under a `Target` is collected by the reader
    // like any import and followed like one, so the walk neither skips an import MSBuild would evaluate nor
    // refuses one it can read. Under a `When` it is NOT a place MSBuild reads at all (MSB4067), so the gate
    // refuses it by name (issue #1066, the maintainer's ruling).
    [Fact]
    public async Task An_idiom_nested_under_a_When_is_refused_as_an_invalid_placeAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Tf("net10.0")),
            ("src/Lambda/Directory.Build.props", Chain("<Choose>", "<When Condition=\"'$(X)' == '1'\">", Imports(PropsChain), "</When>", "</Choose>")),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/Lambda/Lambda.csproj: the Import at src/Lambda/Directory.Build.props:4 sits inside a When, an element that takes no Import (MSB4067), so the gate refuses it"],
            result.Problems);
    }

    [Fact]
    public async Task An_idiom_nested_under_a_Target_is_followedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Tf("net10.0")),
            ("src/Lambda/Directory.Build.props", Chain("<Target Name=\"T\">", Imports(PropsChain), "</Target>")),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net10.0", "Directory.Build.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task An_idiom_nested_under_a_When_that_no_directory_above_carries_is_one_problem_naming_its_lineAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Chain("<Choose>", "<When Condition=\"'$(X)' == '1'\">", Imports(PropsChain), "</When>", "</Choose>")),
            ("a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["a.csproj: the Import at Directory.Build.props:4 sits inside a When, an element that takes no Import (MSB4067), so the gate refuses it"],
            result.Problems);
    }

    // ---- a chain of two levels and the other name

    [Fact]
    public async Task A_chain_of_two_levels_flattens_in_the_evaluation_orderAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Chain("<PropertyGroup>", "<Fw>net10.0</Fw>", "</PropertyGroup>")),
            ("src/Directory.Build.props", Chain(Imports(PropsChain), "<PropertyGroup>", "<TargetFramework>$(Fw)</TargetFramework>", "</PropertyGroup>")),
            ("src/Lambda/Directory.Build.props", Chain(Imports(PropsChain))),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net10.0", "Directory.Build.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_targets_named_idiom_in_a_props_file_is_followed_tooAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", Chain("<PropertyGroup>", "<Fw>net10.0</Fw>", "</PropertyGroup>")),
            ("src/Lambda/Directory.Build.props", Chain(Imports(TargetsChain), "<PropertyGroup>", "<TargetFramework>$(Fw)</TargetFramework>", "</PropertyGroup>")),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net10.0", "Directory.Build.targets", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    // ---- the whole run of a repository shaped like the consumer's (regression)

    [Fact]
    public async Task The_whole_run_of_a_repository_shaped_like_the_consumers_problems_exactly_what_it_problemsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Tf("net10.0")),
            ("src/Lambda/Directory.Build.props", Chain(Imports(PropsChain))),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"),
            ("src/Other/Directory.Build.props", Chain("<PropertyGroup/>")),
            ("src/Other/Other.csproj", Tf("net9.0")),
            ("src/Cond/Cond.csproj", Lines("<Project>", "<PropertyGroup Condition=\"true\">", "<TargetFramework>net8.0</TargetFramework>", "</PropertyGroup>", "</Project>")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            ["src/Cond/Cond.csproj: the TargetFramework 'net8.0' at src/Cond/Cond.csproj:3 carries a Condition"],
            result.Problems);
        Assert.Empty(result.Excluded);
        Assert.Equal(["src/Lambda/Lambda.csproj", "src/Other/Other.csproj"], Paths(result));
        Assert.Equal([("net10.0", "Directory.Build.props", 3)], Frameworks(result.Projects[0]));
        Assert.Equal([("net9.0", "src/Other/Other.csproj", 3)], Frameworks(result.Projects[1]));
    }
}
