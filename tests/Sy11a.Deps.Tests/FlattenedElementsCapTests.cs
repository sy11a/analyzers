using System.Globalization;
using System.Text;
using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The cap of the elements one project's flatten may emit (ruling #986, 2026-10-28): MSBuild re-evaluates a followed file
/// at every import, so a hostile tree makes one file's content stand at many places — the follow cap bounds the takes, not
/// the elements the re-splices multiply into. Every element every level emits counts, all six lists together: a file's own
/// flatten and its re-emission into the parent both. Past the cap the flatten refuses the document whole, one problem naming
/// the project, never a silent stop — the mid-splice refusal carries its own discriminator from the at-cap one (review r34,
/// n1): no element past the cap point appears. The budget is one project's: the props chain's flatten and the project's own
/// flatten share it, and a sibling under a chain of its own still reads. The fixture is the smallest honest one: one shared
/// file with five hundred declarations, imported at ninety-nine, a hundred or a hundred and one places of the root props —
/// every place emitting the file's five hundred elements twice over, once in the file's own flatten and once in the root's
/// re-emission of it. Real git repositories in temp directories.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class FlattenedElementsCapTests
{
    // The cap of the elements one project's flatten may emit, as the production code counts it: a hundred thousand.
    private const int Cap = HeadProjects.MaxFlattenedElements;

    // The wording of the refusal a flatten past the cap is answered with: the cap and the reading it stops at. The project's
    // name the caller prefixes it with.
    private static string Capped()
        => string.Create(CultureInfo.InvariantCulture, $"the flattened evaluation is past the cap of {Cap} elements for one project, so the gate reads it no further");

    // The shared file's declarations: five hundred property definitions, each one
    // an element of the flattened evaluation.
    private const int Declarations = 500;

    // The root props' import places of the shared file. Each place emits the
    // file's five hundred elements twice over — the file's own flatten and the
    // root's re-emission of it — so a place is a thousand elements:
    //   99 places: 99 000 elements, the project's own declaration the 99 001st;
    //  100 places: 100 000 elements, the project's own declaration the 100 001st;
    //  101 places: 101 000 elements, past the cap in the middle of a splice.
    private const int PlacesUnder = 99;

    private const int PlacesAtTheCap = 100;

    private const int PlacesOver = 101;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Lines(params string[] lines) => string.Join('\n', lines) + "\n";

    /// <summary>
    /// A project that declares one framework and nothing else: the framework is the one element the project's own flatten
    /// emits, on line 3.
    /// </summary>
    private static string ProjectWith(string frameworks)
        => Lines(["<Project>", "  <PropertyGroup>", $"    <TargetFramework>{frameworks}</TargetFramework>", "  </PropertyGroup>", "</Project>"]);

    /// <summary>
    /// The shared file the root props imports: one property group holding <paramref name="declarations"/> definitions, each
    /// one an element of the flattened evaluation and none of them a name the resolver refuses.
    /// </summary>
    private static string SharedWith(int declarations)
    {
        StringBuilder text = new("<Project>\n  <PropertyGroup>\n");
        for (int i = 0; i < declarations; i++)
        {
            _ = text.Append("    <P").Append(i).Append('>').Append(i).Append("</P").Append(i).Append(">\n");
        }

        _ = text.Append("  </PropertyGroup>\n</Project>\n");
        return text.ToString();
    }

    /// <summary>
    /// The root props: the shared file imported at <paramref name="places"/> places, each import its own take of the follow
    /// cap and its own splice of the shared file's content. The props file itself declares nothing, so every element the
    /// props chain's flatten emits is the shared file's.
    /// </summary>
    private static string PropsImporting(int places)
    {
        StringBuilder text = new("<Project>\n");
        for (int i = 0; i < places; i++)
        {
            _ = text.Append("  <Import Project=\"shared.props\" />\n");
        }

        _ = text.Append("</Project>\n");
        return text.ToString();
    }

    private static IReadOnlyDictionary<string, string> FilesOf(int places)
    {
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Directory.Build.props"] = PropsImporting(places),
            ["shared.props"] = SharedWith(Declarations),
            ["src/a/a.csproj"] = ProjectWith("net10.0"),
        };
    }

    private static async Task<HeadProjectsResult> ReadAsync(TempRepository repository)
    {
        HeadCommitResult read = await HeadCommit.ReadAsync(repository.WorkDirectory, "HEAD", Token);
        HeadCommit head = read.Head ?? throw new InvalidOperationException(read.Problem);
        return await HeadProjects.ReadAsync(head, [], Token);
    }

    private static (string Moniker, string Path, int Line)[] Frameworks(HeadProject project)
        => [.. project.Frameworks.Frameworks.Select(f => (f.Moniker, f.Path, f.Line))];

    private static string[] Paths(HeadProjectsResult result) => [.. result.Projects.Select(p => p.Path)];

    // ---- the flatten past the cap

    // A hundred and one places of five hundred declarations: the props chain's
    // flatten emits 101 000 elements, past the cap of 100 000 in the middle of a
    // splice, so the document is refused whole and the project is not answered
    // for — one problem, the project's name prefixed.
    [Fact]
    public async Task A_flatten_past_the_cap_of_elements_is_one_refusal_naming_the_projectAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(FilesOf(PlacesOver), Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: {Capped()}"],
            result.Problems);
    }

    // ---- the flatten under the cap

    // Ninety-nine places of five hundred declarations: 99 000 elements, and the
    // project's own declaration the 99 001st — under the cap, so the tree is read
    // clean and the project's own value stands.
    [Fact]
    public async Task A_flatten_just_under_the_cap_of_elements_reads_cleanAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(FilesOf(PlacesUnder), Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
        Assert.Equal([("net10.0", "src/a/a.csproj", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    // ---- the budget is one project's

    // A hundred places of five hundred declarations: the props chain's flatten
    // emits exactly the hundred thousand elements the cap allows, and the
    // project's own declaration is the hundred thousand and first element — the
    // budget is the one project's, the props chain's flatten and the project's
    // own flatten sharing it.
    [Fact]
    public async Task The_element_budget_is_one_projects_the_props_chain_and_the_project_togetherAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(FilesOf(PlacesAtTheCap), Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: {Capped()}"],
            result.Problems);
    }

    // ---- the mid-splice refusal distinguished from the at-cap one (review r34, n1)

    // The at-cap row above and the mid-splice row below answer with the same one message, so the mid-splice row carries
    // its own discriminator: the root props writes a conditioned declaration AFTER its hundred and one import places —
    // an element of the same flatten that stands past the cap point — and the sibling project under a chain of its own
    // reads beside it. The refusal names the project (not the sibling), and the element past the cap point NEVER
    // appears: the document is refused whole, so the conditioned declaration's own refusal joins no list, and a flatten
    // that silently stored past the cap and resolved the document would answer that other refusal — or a wrong
    // declaration — instead of the cap's one problem.
    [Fact]
    public async Task A_flatten_past_the_cap_mid_splice_names_the_project_and_no_element_past_the_cap_appearsAsync()
    {
        StringBuilder tail = new();
        for (int i = 0; i < PlacesOver; i++)
        {
            _ = tail.Append("  <Import Project=\"shared.props\" />\n");
        }

        _ = tail.Append("  <PropertyGroup>\n    <TargetFramework Condition=\"true\">net6.0</TargetFramework>\n  </PropertyGroup>\n");
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Directory.Build.props"] = "<Project>\n" + tail + "</Project>\n",
                ["shared.props"] = SharedWith(Declarations),
                ["src/a/a.csproj"] = ProjectWith("net10.0"),
                ["src/b/Directory.Build.props"] = "<Project />",
                ["src/b/b.csproj"] = ProjectWith("net9.0"),
            },
            Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: {Capped()}"],
            result.Problems);
    }
}
