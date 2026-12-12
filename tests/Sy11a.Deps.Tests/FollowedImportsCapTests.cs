using System.Globalization;
using System.Text;
using Sy11a.Deps.Inputs;
using static Sy11a.Deps.Tests.CheckHarness;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The cap of the imports one project's evaluated-files walk follows (issue #971, review 971 m2): the walk of one project
/// follows at most ten thousand imports — the chain idioms and the literal imports together — and every recognized import past
/// the cap is one refusal in the follow family's wording, never a silent skip. The count is taken when the walk takes the
/// import, before the resolution answers, so a repeat of a file the visited set dedupes costs the walk its look and counts
/// like any other: ten thousand and one imports of one file are ten thousand and one takes. The fixture is the smallest honest
/// one: one tracked targets file carries the imports and every one of them names a tracked file, so the cap is reached with one
/// file of ten thousand lines instead of ten thousand files of the tree. Real git repositories in temp directories.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class FollowedImportsCapTests
{
    // The cap of the followed imports of one project's walk, as the production
    // code counts it: ten thousand, the head's own cap of tracked projects.
    private const int Cap = 10_000;

    // The wording of the refusal a recognized import past the cap is answered
    // with: the follow family's shape, naming the project, the import's place
    // and the cap.
    private const string Capped = "is past the cap of 10000 followed imports for one project, so the gate follows it no further";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Tf(string frameworks, string name = "TargetFramework")
        => $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <{name}>{frameworks}</{name}>\n  </PropertyGroup>\n</Project>\n";

    /// <summary>
    /// The targets file that carries the imports: every import names one of
    /// the tracked files, so the walk takes one import per line and the
    /// visited set dedupes the targets — the count the cap bounds is the count
    /// of the imports, not the count of the files. The <c>k</c>-th import sits
    /// at line <c>k + 1</c>, the <c>&lt;Project&gt;</c> element taking the
    /// first line.
    /// </summary>
    private static string TargetsWith(params (int Count, string Target)[] imports)
    {
        StringBuilder text = new("<Project>\n");
        foreach ((int count, string target) in imports)
        {
            for (int i = 0; i < count; i++)
            {
                _ = text.Append("<Import Project=\"").Append(target).Append("\" />\n");
            }
        }

        _ = text.Append("</Project>\n");
        return text.ToString();
    }

    private static IReadOnlyDictionary<string, string> FilesOf(params (int Count, string Target)[] imports)
    {
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Directory.Build.targets"] = TargetsWith(imports),
            ["x.targets"] = "<Project />",
            ["y.targets"] = "<Project />",
            ["src/a/a.csproj"] = Tf("net10.0"),
        };
    }

    /// <summary>
    /// The repository whose ancestor's targets file carries the chain idiom
    /// beside the literal imports: the chain names the props file the root
    /// carries, so it resolves and costs no problem of its own, and the
    /// literals name the file beside them.
    /// </summary>
    private static IReadOnlyDictionary<string, string> FilesWithAChain(int count)
    {
        StringBuilder targets = new("<Project>\n<Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" />\n");
        for (int i = 0; i < count; i++)
        {
            _ = targets.Append("<Import Project=\"x.targets\" />\n");
        }

        _ = targets.Append("</Project>\n");

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Directory.Build.props"] = "<Project />",
            ["src/Directory.Build.targets"] = targets.ToString(),
            ["src/x.targets"] = "<Project />",
            ["src/a/a.csproj"] = Tf("net10.0"),
        };
    }

    private static async Task<HeadProjectsResult> ReadAsync(TempRepository repository)
    {
        HeadCommitResult read = await HeadCommit.ReadAsync(repository.WorkDirectory, "HEAD", Token);
        HeadCommit head = read.Head ?? throw new InvalidOperationException(read.Problem);
        return await HeadProjects.ReadAsync(head, [], Token);
    }

    private static string[] Paths(HeadProjectsResult result) => [.. result.Projects.Select(p => p.Path)];

    private static string CappedAt(int line)
        => CappedAt("Directory.Build.targets", line);

    private static string CappedAt(string file, int line)
        => string.Create(CultureInfo.InvariantCulture, $"src/a/a.csproj: the Import at {file}:{line} {Capped}");

    // ---- the walk under the cap

    // Ten thousand imports of one tracked file: the walk follows them all and
    // refuses none, for the cap is ten thousand takes and the walk took
    // exactly that many.
    [Fact]
    public async Task A_walk_of_exactly_the_cap_follows_every_import_and_refuses_noneAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(FilesOf((Cap, "x.targets")), Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    // The same ten thousand takes over two tracked files: the cap is on the
    // takes of one project, not on the files it reaches.
    [Fact]
    public async Task A_walk_of_exactly_the_cap_over_two_files_refuses_noneAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(FilesOf((Cap / 2, "x.targets"), (Cap / 2, "y.targets")), Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    // ---- the walk past the cap

    // The count is taken when the walk takes the import, before the resolution
    // answers: the ten thousand and one imports of one file are ten thousand
    // and one takes, though the visited set dedupes every target but the
    // first. A count that skipped the repeats would leave the walk at one take
    // and refuse nothing.
    [Fact]
    public async Task The_import_past_the_cap_is_one_refusal_naming_the_project_and_the_importAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(FilesOf((Cap + 1, "x.targets")), Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal([CappedAt(10_002)], result.Problems);
    }

    // The chains and the literals count together: the walk takes the chain
    // idiom of the file beside its literal imports, so the last of the ten
    // thousand literals is the ten thousand and first take and is refused. A
    // count that skipped the chains would leave the walk at ten thousand takes
    // and refuse nothing.
    [Fact]
    public async Task A_chain_import_counts_as_a_take_beside_the_literalsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(FilesWithAChain(Cap), Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal([CappedAt("src/Directory.Build.targets", 10_002)], result.Problems);
    }

    // ---- the problems past the cap of the log

    [Fact]
    public async Task The_refusals_past_the_cap_of_the_log_end_with_one_closing_lineAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(FilesOf((Cap + 101, "x.targets")), Token);

        HeadProjectsResult result = await ReadAsync(repository);

        // A hundred refusals are listed whole and the hundred and first is
        // withheld: the log's own cap closes the report.
        Assert.Equal(101, result.Problems.Count);
        Assert.Equal(CappedAt(10_002), result.Problems[0]);
        Assert.Equal(CappedAt(10_101), result.Problems[99]);
        Assert.Equal("more problems not listed", result.Problems[100]);
    }

    // ---- the command

    [Fact]
    public async Task A_walk_past_the_cap_exits_2_with_the_SYV_TFM_lineAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(FilesOf((Cap + 1, "x.targets")), Token);

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(["sy11a-deps: SYV-TFM: " + CappedAt(10_002)], ErrorLines(run));
    }
}
