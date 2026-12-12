using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The evaluated-files walk of one project (issue #966): a file MSBuild imports around the project that carries the documented
/// <c>GetPathOfFileAbove</c> idiom is not refused for that import, the file the idiom names joins the walk and is checked the
/// same way, and a chain no directory above carries is one problem naming the project and the import's place. An import that is
/// not the idiom — the <c>Sdk</c>-attribute form included (review r34, n4) — is refused as it was. Real git repositories in
/// temp directories.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class ChainEvaluatedFilesTests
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

    private static async Task<HeadProjectsResult> ReadAsync(TempRepository repository)
    {
        HeadCommitResult read = await HeadCommit.ReadAsync(repository.WorkDirectory, "HEAD", Token);
        HeadCommit head = read.Head ?? throw new InvalidOperationException(read.Problem);
        return await HeadProjects.ReadAsync(head, [], Token);
    }

    private static string[] Paths(HeadProjectsResult result) => [.. result.Projects.Select(p => p.Path)];

    // ---- a targets file that chains to an ancestor targets file

    [Fact]
    public async Task A_targets_file_that_chains_to_an_ancestor_targets_file_is_not_refused_for_the_importAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project />"),
            ("src/Directory.Build.targets", Chain(Imports(TargetsChain))),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task The_ancestor_the_chain_reaches_is_checked_once_and_gives_one_problemAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"),
            ("src/Directory.Build.targets", Chain(Imports(TargetsChain))),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    [Fact]
    public async Task The_file_the_chain_reaches_is_checked_the_same_way_as_any_otherAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", Chain("<PropertyGroup>", "<CustomAfterMicrosoftCommonTargets>x</CustomAfterMicrosoftCommonTargets>", "</PropertyGroup>")),
            ("src/Directory.Build.targets", Chain(Imports(TargetsChain))),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the property 'CustomAfterMicrosoftCommonTargets' at Directory.Build.targets:3 may set the target frameworks or change the files MSBuild imports"],
            result.Problems);
    }

    [Fact]
    public async Task An_import_in_the_file_the_chain_reaches_is_refused_as_it_is_anywhere_elseAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", Chain("<Import Project=\"other.targets\" />")),
            ("src/Directory.Build.targets", Chain(Imports(TargetsChain))),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.targets:2 names other.targets, which is not a blob in the repository"],
            result.Problems);
    }

    [Fact]
    public async Task A_chain_of_two_levels_is_followed_to_the_ancestor_that_carries_the_nameAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"),
            ("src/Directory.Build.targets", Chain(Imports(TargetsChain))),
            ("src/a/Directory.Build.targets", Chain(Imports(TargetsChain))),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    [Fact]
    public async Task A_chain_no_directory_above_carries_is_one_problem_naming_the_project_and_the_importAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/Directory.Build.targets", Chain(Imports(TargetsChain))),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/Directory.Build.targets:2 chains to Directory.Build.targets, which no directory above carries"],
            result.Problems);
    }

    // ---- a targets file that chains to a props file

    [Fact]
    public async Task A_props_file_the_chain_reaches_joins_the_walk_and_is_clean_when_it_says_nothingAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/Directory.Build.props", "<Project />"),
            ("src/a/Directory.Build.props", "<Project />"),
            ("src/a/Directory.Build.targets", Chain(Imports(PropsChain))),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_props_file_the_chain_reaches_is_refused_when_it_mentions_the_propertyAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/Directory.Build.props", "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"),
            ("src/a/Directory.Build.props", "<Project />"),
            ("src/a/Directory.Build.targets", Chain(Imports(PropsChain))),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'src/Directory.Build.props' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    // ---- an import that is not the idiom

    [Fact]
    public async Task A_near_miss_idiom_in_a_targets_file_is_refused_as_it_wasAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", Chain(Imports("$([MSBuild]::GetPathOfFileAbove('Directory.Build.targets', '$(MSBuildThisFileDirectory)'))"))),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.targets:2 imports a file the gate does not read"],
            result.Problems);
    }

    // The idiom that carries an Sdk attribute is not the chain, whatever its Project names (review r34, n4): the
    // evaluated walk refuses it as a non-chain import, exactly as it did before the gate followed any chain — the SDK
    // form resolves to the SDK's own props and targets, imports the gate does not open.
    [Fact]
    public async Task An_idiom_that_carries_an_Sdk_attribute_is_refused_as_a_non_chain_importAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", Chain($"<Import Sdk=\"Microsoft.NET.Sdk\" Project=\"{PropsChain}\" />")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.targets:2 imports a file the gate does not read"],
            result.Problems);
    }
}
