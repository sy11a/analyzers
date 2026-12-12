using System.Globalization;
using System.Text;
using Sy11a.Deps.Cli;
using Sy11a.Deps.Inputs;
using Sy11a.Deps.Rules;
using Sy11a.Gate;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The projects of a head read from git objects (0011 R-062, plan rulings "Which projects SYV0022 reads", "Excluded projects"
/// and "Target frameworks without a build"): every tracked project whether a solution lists it or not, the solutions checked
/// against the tree, the exclude globs, the build files MSBuild evaluates around a project, the build files in another case,
/// the cap of the problem list, the cap of the excluded list in its count and in its line length and the flag of the
/// paths it withheld (review 967 M1), and every link, gitlink, oversize or unreadable blob as one problem naming the file.
/// Real git repositories in temp directories; nothing reads the work tree after the commit.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class HeadProjectsTests
{
    private const string DifferentCase = "a build file in a different case; rename it to ";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string At(string file, int line) => string.Create(CultureInfo.InvariantCulture, $"{file}:{line}");

    private static string Tf(string frameworks, string name = "TargetFramework")
        => $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <{name}>{frameworks}</{name}>\n  </PropertyGroup>\n</Project>\n";

    private static string Sln(params string[] projectPaths)
    {
        StringBuilder text = new("Microsoft Visual Studio Solution File, Format Version 12.00\n");
        foreach (string path in projectPaths)
        {
            _ = text.Append("Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"x\", \"").Append(path).Append("\", \"{11111111-1111-1111-1111-111111111111}\"\nEndProject\n");
        }

        return text.ToString();
    }

    private static string Slnx(params string[] elements) => "<Solution>\n" + string.Join('\n', elements) + "\n</Solution>\n";

    private static async Task<HeadProjectsResult> ReadAsync(TempRepository repository, params string[] excludeGlobs)
    {
        HeadCommitResult read = await HeadCommit.ReadAsync(repository.WorkDirectory, "HEAD", Token);
        HeadCommit head = read.Head ?? throw new InvalidOperationException(read.Problem);
        return await HeadProjects.ReadAsync(head, excludeGlobs, Token);
    }

    private static (string Moniker, string Path, int Line)[] Frameworks(HeadProject project)
        => [.. project.Frameworks.Frameworks.Select(f => (f.Moniker, f.Path, f.Line))];

    private static string[] Paths(HeadProjectsResult result) => [.. result.Projects.Select(p => p.Path)];

    // ---- which projects are read

    [Fact]
    public async Task A_project_no_solution_lists_is_read_at_the_line_of_its_valueAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Empty(result.Excluded);
        HeadProject project = Assert.Single(result.Projects);
        Assert.Equal("src/a/a.csproj", project.Path);
        Assert.Equal([("net10.0", "src/a/a.csproj", 3)], Frameworks(project));
    }

    [Fact]
    public async Task Projects_of_every_language_and_every_case_are_read_in_path_orderAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("z/z.vbproj", Tf("net8.0")),
            ("b/b.fsproj", Tf("net9.0")),
            ("a/a.csproj", Tf("net10.0")),
            ("C/C.CSPROJ", Tf("net7.0")),
            ("notes/readme.txt", "net6.0"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["C/C.CSPROJ", "a/a.csproj", "b/b.fsproj", "z/z.vbproj"], Paths(result));
    }

    [Fact]
    public async Task A_multi_targeted_project_declares_each_framework_at_the_same_lineAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net10.0;net9.0-windows", "TargetFrameworks")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal([("net10.0", "a.csproj", 3), ("net9.0-windows", "a.csproj", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task The_head_is_the_objects_and_an_edit_or_a_delete_in_the_work_tree_changes_nothingAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net10.0")), ("b.csproj", Tf("net9.0")));
        RepositoryFiles.Write(repository, "a.csproj", Tf("net6.0"));
        File.Delete(Path.Combine(repository.WorkDirectory, "b.csproj"));
        RepositoryFiles.Write(repository, "c.csproj", Tf("net5.0"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["a.csproj", "b.csproj"], Paths(result));
        Assert.Equal("net10.0", Frameworks(result.Projects[0])[0].Moniker);
    }

    [Fact]
    public async Task A_file_with_a_byte_order_mark_is_readAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(new Dictionary<string, string>(StringComparer.Ordinal), Token);
        RepositoryFiles.WriteBytes(repository, "a.csproj", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Tf("net10.0"))]);
        await RepositoryFiles.CommitAsync(repository, "change", Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal("net10.0", Frameworks(Assert.Single(result.Projects))[0].Moniker);
    }

    [Fact]
    public async Task A_head_with_no_project_is_an_empty_cleanAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("readme.md", "hello"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Empty(result.Problems);
        Assert.Empty(result.Excluded);
        Assert.False(result.HasProblems);
    }

    [Fact]
    public async Task One_project_the_read_refuses_does_not_hide_the_others_but_is_a_problem_naming_itAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a/a.csproj", Tf("net10.0")), ("b/b.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["a/a.csproj"], Paths(result));
        Assert.Equal(["b/b.csproj: no target framework is declared"], result.Problems);
        Assert.True(result.HasProblems);
    }

    // ---- props

    [Fact]
    public async Task The_nearest_props_above_the_project_supplies_the_valueAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Tf("net6.0")),
            ("src/Directory.Build.props", Tf("net9.0")),
            ("src/a/a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net9.0", "src/Directory.Build.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_props_further_up_counts_only_through_an_import_so_the_project_has_no_declarationAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Tf("net6.0")),
            ("src/Directory.Build.props", "<Project><PropertyGroup/></Project>"),
            ("src/a/a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(["src/a/a.csproj: no target framework is declared"], result.Problems);
    }

    [Fact]
    public async Task A_project_with_its_own_value_overrides_the_propsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.props", Tf("net6.0")), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal([("net10.0", "a.csproj", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_conditioned_value_in_the_props_is_a_problem_naming_the_projectAsync()
    {
        const string props = "<Project>\n<PropertyGroup Condition=\"true\">\n<TargetFramework>net8.0</TargetFramework>\n</PropertyGroup>\n</Project>";
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.props", props), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            ["a.csproj: the TargetFramework 'net8.0' at Directory.Build.props:3 carries a Condition"],
            result.Problems);
    }

    // ---- the cross-project write of the two files the gate reads (issue #993)

    private const string CrossWriteTail = "may set another project's target frameworks";

    // A project declaring net10.0 whose own `Target` writes a moniker into
    // another project across a `Projects` attribute: the write sits in the
    // project's own document, so the two-file read's pre-check refuses it —
    // or clears it when the moniker equals the target's own declaration.
    // The write names the moniker literally: a `Properties` list that
    // carries an expansion token is one the gate cannot read (review r40,
    // M1), and such a write is collected with no moniker the equality could
    // ever clear.
    private static string ProjectWithWrite(string moniker)
    {
        return "<Project Sdk=\"Microsoft.NET.Sdk\">\n<PropertyGroup>\n<TargetFramework>net10.0</TargetFramework>\n</PropertyGroup>\n<Target Name=\"T\">\n"
            + $"<MSBuild Projects=\"b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Debug;TargetFramework={moniker}\" />\n"
            + "</Target>\n</Project>\n";
    }

    // A props file whose `Target` writes a moniker into another project
    // across a `Projects` attribute: the write sits in the props chain
    // of every project the file stands above, so the two-file read's
    // pre-check judges it for each of them — the base it resolves a
    // literal entry against is the project the read is on.
    private static string PropsWithWrite(string projects, string moniker)
    {
        return "<Project>\n<Target Name=\"T\">\n"
            + $"<MSBuild Projects=\"{projects}\" Targets=\"GetTargetPath\" Properties=\"Configuration=Debug;TargetFramework={moniker}\" />\n"
            + "</Target>\n</Project>\n";
    }

    // The base a literal entry resolves against, at the two-file read
    // (review r44, M1): MSBuild resolves an item spec against the
    // project the build is on, so a bare relative entry names the
    // target the PROJECT's own directory holds — not the one the
    // writing file's own directory holds. The two bases differ only
    // where the write sits in a props that is not the project's own
    // directory: a write in the project's own file and a props in the
    // project's own directory share the base.
    //
    // The first read is the shape the review names: the write in the
    // root props, the entry a bare name, the twins at the root and
    // under `src/a`. It cannot show the base, for the root props is
    // the nearest props of every project of the head: the write stands
    // in the chain of the target it names, that target's own
    // declaration cannot be read (a target whose own files carry a
    // write answers nothing), and the equality is UNKNOWN — so every
    // project refuses, the writing file's own base giving the very
    // same answer.
    //
    // The second read keeps the write in the root props and the project
    // under `src/a`, and names the twins one directory deeper, where a
    // clean props stands between the twin under the project and the
    // write: that twin's own declaration is read (net10.0), the moniker
    // the write names equals it, and the write is exempt — the project
    // under `src/a` is clean. The writing file's own base would have
    // named the root, where the entry names nothing, and the write
    // would have refused: the row discriminates the two bases.
    [Fact]
    public async Task A_literal_entry_in_a_props_names_the_target_against_the_project_the_read_is_onAsync()
    {
        using TempRepository beside = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", PropsWithWrite("b.csproj", "net10.0")),
            ("b.csproj", Tf("net8.0")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/a/b.csproj", Tf("net10.0")));
        using TempRepository deeper = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", PropsWithWrite("d/b.csproj", "net10.0")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/a/d/Directory.Build.props", "<Project />"),
            ("src/a/d/b.csproj", Tf("net10.0")));

        HeadProjectsResult besideResult = await ReadAsync(beside);
        HeadProjectsResult deeperResult = await ReadAsync(deeper);

        Assert.Equal(
            [
                $"b.csproj: the MSBuild task at Directory.Build.props:3 {CrossWriteTail}",
                $"src/a/a.csproj: the MSBuild task at Directory.Build.props:3 {CrossWriteTail}",
                $"src/a/b.csproj: the MSBuild task at Directory.Build.props:3 {CrossWriteTail}",
            ],
            besideResult.Problems);
        Assert.Empty(besideResult.Projects);

        Assert.Empty(deeperResult.Problems);
        Assert.Equal(["src/a/a.csproj", "src/a/d/b.csproj"], Paths(deeperResult));
        Assert.Equal([("net10.0", "src/a/a.csproj", 3)], Frameworks(deeperResult.Projects[0]));
    }

    [Fact]
    public async Task A_write_in_the_project_whose_moniker_diverges_from_the_targets_own_refusesAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithWrite("net8.0")),
            ("src/a/b.csproj", Tf("net9.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["src/a/b.csproj"], Paths(result));
        Assert.Equal([$"src/a/a.csproj: the MSBuild task at src/a/a.csproj:6 {CrossWriteTail}"], result.Problems);
    }

    [Fact]
    public async Task A_write_in_the_project_whose_moniker_equals_the_targets_own_is_cleanAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", ProjectWithWrite("net9.0")),
            ("src/a/b.csproj", Tf("net9.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal([("net10.0", "src/a/a.csproj", 3)], Frameworks(result.Projects[0]));
        Assert.Equal(["src/a/a.csproj", "src/a/b.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_write_in_the_nearest_props_refuses_naming_the_props_file_and_its_lineAsync()
    {
        const string props = "<Project>\n<Target Name=\"T\">\n<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Debug;TargetFramework=net8.0\" />\n</Target>\n</Project>\n";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/Directory.Build.props", props),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal([$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.props:3 {CrossWriteTail}"], result.Problems);
    }

    // The write whose list the gate cannot read: the moniker the equality
    // would clear is one the gate never sees, for MSBuild expands the list
    // before the task parses it (review r40, M1).
    [Fact]
    public async Task A_write_whose_list_the_gate_cannot_read_refusesAsync()
    {
        const string project = "<Project Sdk=\"Microsoft.NET.Sdk\">\n<PropertyGroup>\n<TargetFramework>net10.0</TargetFramework>\n</PropertyGroup>\n<Target Name=\"T\">\n"
            + "<MSBuild Projects=\"b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=$(Configuration);TargetFramework=net9.0\" />\n"
            + "</Target>\n</Project>\n";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", project),
            ("src/a/b.csproj", Tf("net9.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["src/a/b.csproj"], Paths(result));
        Assert.Equal([$"src/a/a.csproj: the MSBuild task at src/a/a.csproj:6 {CrossWriteTail}"], result.Problems);
    }

    // R-c: a framework name in a pair list the equal-moniker arm cannot
    // read — the machinery reads the written moniker off `Properties`
    // alone — names a framework whose value the gate never sees, and
    // the write refuses whatever the target declares.
    [Theory]
    [InlineData("AdditionalProperties=\"TargetFramework=net9.0\"")]
    [InlineData("AdditionalProperties=\"TargetFrameworks=net9.0\"")]
    public async Task A_framework_name_in_a_list_the_equal_moniker_arm_cannot_read_refusesAsync(string attributes)
    {
        string project = "<Project Sdk=\"Microsoft.NET.Sdk\">\n<PropertyGroup>\n<TargetFramework>net10.0</TargetFramework>\n</PropertyGroup>\n<Target Name=\"T\">\n"
            + $"<MSBuild Projects=\"b.csproj\" Targets=\"GetTargetPath\" {attributes} />\n"
            + "</Target>\n</Project>\n";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", project),
            ("src/a/b.csproj", Tf("net9.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["src/a/b.csproj"], Paths(result));
        Assert.Equal([$"src/a/a.csproj: the MSBuild task at src/a/a.csproj:6 {CrossWriteTail}"], result.Problems);
    }

    // R-c: a pair list whose every name is `Configuration` or `Platform`
    // names nothing the contract refuses — no framework, no moniker —
    // and the write is judged by its entries alone.
    [Fact]
    public async Task A_pair_list_of_allowlisted_names_names_no_framework_and_is_cleanAsync()
    {
        const string project = "<Project Sdk=\"Microsoft.NET.Sdk\">\n<PropertyGroup>\n<TargetFramework>net10.0</TargetFramework>\n</PropertyGroup>\n<Target Name=\"T\">\n"
            + "<MSBuild Projects=\"b.csproj\" Targets=\"GetTargetPath\" AdditionalProperties=\"Configuration=Debug;Platform=AnyCPU\" />\n"
            + "</Target>\n</Project>\n";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", project),
            ("src/a/b.csproj", Tf("net9.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/a/b.csproj"], Paths(result));
    }

    // R-c judges four lists — `Properties`, `AdditionalProperties`,
    // `RemoveProperties`, `GlobalPropertiesToRemove` — and no others: an
    // attribute outside them, `UndefineProperties` included, is no list
    // the contract reads, and the write is judged without it (the
    // unbound-list refusal of review r42 is gone with the allowlist).
    [Fact]
    public async Task An_UndefineProperties_attribute_is_no_list_the_contract_judgesAsync()
    {
        const string project = "<Project Sdk=\"Microsoft.NET.Sdk\">\n<PropertyGroup>\n<TargetFramework>net10.0</TargetFramework>\n</PropertyGroup>\n<Target Name=\"T\">\n"
            + "<MSBuild Projects=\"b.csproj\" Targets=\"GetTargetPath\" UndefineProperties=\"TargetFramework\" />\n"
            + "</Target>\n</Project>\n";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/a.csproj", project),
            ("src/a/b.csproj", Tf("net9.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/a/b.csproj"], Paths(result));
    }

    // ---- targets and rsp

    [Theory]
    [InlineData("Directory.Build.targets", "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>")]
    [InlineData("Directory.Build.targets", "<Project><PropertyGroup><targetframeworks>net8.0</targetframeworks></PropertyGroup></Project>")]
    [InlineData("Directory.Build.rsp", "-p:TargetFramework=net8.0")]
    [InlineData("Directory.Build.rsp", "/p:TARGETFRAMEWORKS=net8.0")]
    [InlineData("Directory.Build.rsp", "--p:TargetFramework=net8.0")]
    [InlineData("Directory.Build.rsp", "-rp:TargetFramework=net8.0")]
    [InlineData("Directory.Build.rsp", "/restoreProperty:TargetFramework=net8.0")]
    public async Task A_targets_or_rsp_that_mentions_the_property_in_any_case_is_a_problem_naming_project_and_fileAsync(string name, string text)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, (name, text), ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal([$"src/a/a.csproj: '{name}' mentions TargetFramework, so it may set the target frameworks"], result.Problems);
    }

    [Fact]
    public async Task A_targets_that_only_mentions_the_property_in_a_comment_is_no_problemAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project><!-- TARGETFRAMEWORK --></Project>"),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_targets_in_the_projects_own_directory_is_found_tooAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/Directory.Build.targets", "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            ["src/a/a.csproj: 'src/a/Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    [Fact]
    public async Task A_targets_that_does_not_mention_the_property_or_sits_elsewhere_changes_nothingAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project><Target Name=\"x\" /></Project>"),
            ("Directory.Build.rsp", "-nologo"),
            ("other/Directory.Build.targets", "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_targets_several_projects_share_is_a_problem_for_each_of_themAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"),
            ("a/a.csproj", Tf("net10.0")),
            ("b/b.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            [
                "a/a.csproj: 'Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks",
                "b/b.csproj: 'Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks",
            ],
            result.Problems);
    }

    // ---- the build files in another case

    [Fact]
    public async Task A_props_whose_name_differs_in_case_is_a_problem_naming_the_file_and_the_rename_and_the_exact_lookup_misses_itAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("directory.build.props", Tf("net9.0")),
            ("src/a/a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            [
                "directory.build.props: " + DifferentCase + "Directory.Build.props",
                "src/a/a.csproj: no target framework is declared",
            ],
            result.Problems);
    }

    [Fact]
    public async Task A_props_under_a_directory_that_differs_in_case_is_a_problem_naming_the_file_and_the_pathAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("SRC/Directory.Build.props", Tf("net9.0")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["SRC/Directory.Build.props: " + DifferentCase + "src/Directory.Build.props"], result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_targets_and_an_rsp_in_another_case_are_problems_tooAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/Directory.Build.RSP", "-nologo"),
            ("src/Directory.build.targets", "<Project/>"),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            [
                "src/a/Directory.Build.RSP: " + DifferentCase + "Directory.Build.rsp",
                "src/Directory.build.targets: " + DifferentCase + "Directory.Build.targets",
            ],
            result.Problems);
    }

    [Fact]
    public async Task The_exact_spelling_beside_one_in_another_case_reports_only_the_other_caseAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Tf("net9.0")),
            ("directory.build.props", Tf("net8.0")),
            ("a.csproj", "<Project><PropertyGroup/></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["directory.build.props: " + DifferentCase + "Directory.Build.props"], result.Problems);
        Assert.Equal([("net9.0", "Directory.Build.props", 3)], Frameworks(Assert.Single(result.Projects)));
    }

    [Fact]
    public async Task A_build_file_in_another_case_that_is_not_above_the_project_is_not_a_problemAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("other/directory.build.props", Tf("net9.0")),
            ("src/a/b/directory.build.props", Tf("net9.0")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
    }

    // ---- the cap of the problem list

    private static IReadOnlyDictionary<string, string> ManyProjectFiles(int count)
    {
        Dictionary<string, string> files = new(StringComparer.Ordinal) { ["directory.build.props"] = Tf("net9.0") };
        for (int i = 0; i < count; i++)
        {
            string name = "p" + i.ToString("D3", CultureInfo.InvariantCulture);
            files[$"src/{name}/{name}.csproj"] = Tf("net10.0");
        }

        return files;
    }

    [Fact]
    public async Task A_hundred_problems_are_listed_whole_with_no_closing_lineAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(ManyProjectFiles(100), Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(100, result.Problems.Count);
        Assert.DoesNotContain(result.Problems, p => string.Equals(p, "more problems not listed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Past_a_hundred_problems_the_walk_stops_and_one_closing_line_says_so_Async()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(ManyProjectFiles(150), Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(101, result.Problems.Count);
        Assert.All(result.Problems.Take(100), p => Assert.Equal("directory.build.props: " + DifferentCase + "Directory.Build.props", p));
        Assert.Equal("more problems not listed", result.Problems[100]);
        Assert.Equal(100, result.Projects.Count);
    }

    [Fact]
    public async Task A_hundred_and_first_project_is_withheld_with_the_closing_lineAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(ManyProjectFiles(101), Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(101, result.Problems.Count);
        Assert.Equal("more problems not listed", result.Problems[^1]);
    }

    // ---- solutions

    [Fact]
    public async Task A_solution_that_lists_only_projects_the_tree_carries_is_no_problemAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.sln", Sln(@"src\a\a.csproj")),
            ("tools/tools.slnx", Slnx("<Project Path=\"../src/a/a.csproj\" />")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_sln_that_lists_a_missing_project_is_a_problem_naming_solution_and_projectAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.sln", Sln(@"src\a\a.csproj", @"src\missing\missing.csproj")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["app.sln: lists 'src/missing/missing.csproj', which is not a blob in the repository"], result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_slnx_that_lists_a_missing_project_in_a_nested_folder_is_a_problemAsync()
    {
        string solution = Slnx("<Folder Name=\"/f/\"><Folder Name=\"/f/g/\"><Project Path=\"gone/gone.csproj\" /></Folder></Folder>");
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("app.slnx", solution), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["app.slnx: lists 'gone/gone.csproj', which is not a blob in the repository"], result.Problems);
    }

    [Fact]
    public async Task A_solution_in_a_subdirectory_resolves_its_paths_against_that_directoryAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("tools/tools.sln", Sln("x.csproj")),
            ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["tools/tools.sln: lists 'tools/x.csproj', which is not a blob in the repository"], result.Problems);
    }

    [Fact]
    public async Task A_solution_in_upper_case_is_read_tooAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("APP.SLN", Sln("gone.csproj")), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["APP.SLN: lists 'gone.csproj', which is not a blob in the repository"], result.Problems);
    }

    [Fact]
    public async Task A_slnx_that_lists_a_directory_under_a_project_name_is_not_a_blob_eitherAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.slnx", Slnx("<Project Path=\"src/a\" />")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["app.slnx: lists 'src/a', which is not a blob in the repository"], result.Problems);
    }

    [Fact]
    public async Task A_solution_entry_outside_the_repository_is_a_problemAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("app.sln", Sln(@"..\x\x.csproj")), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal([@"app.sln: lists '..\x\x.csproj', which is not inside the repository"], result.Problems);
    }

    [Fact]
    public async Task A_text_that_is_not_a_solution_is_a_problem_naming_itAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("app.sln", "nothing"), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["app.sln: not a Visual Studio solution"], result.Problems);
    }

    [Fact]
    public async Task A_slnx_with_a_DTD_or_malformed_is_a_problem_and_never_an_exceptionAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("a.slnx", "<!DOCTYPE Solution><Solution/>"),
            ("b.slnx", "<Solution><Project>"),
            ("x.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(2, result.Problems.Count);
        Assert.Equal("a.slnx: a DTD is not read", result.Problems[0]);
        Assert.StartsWith("b.slnx: not well-formed XML: ", result.Problems[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_slnf_is_not_read_even_when_it_lists_what_the_tree_lacksAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.slnf", "{\"solution\":{\"path\":\"app.sln\",\"projects\":[\"gone/gone.csproj\"]}}"),
            ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
    }

    [Fact]
    public async Task A_symlinked_solution_is_a_problem_and_never_followedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(new Dictionary<string, string>(StringComparer.Ordinal) { ["a.csproj"] = Tf("net10.0") }, Token);
        RepositoryFiles.Link(repository, "app.sln", "/etc/hostname");
        await RepositoryFiles.CommitAsync(repository, "change", Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["app.sln: a symbolic link is not read as file content"], result.Problems);
    }

    // ---- links, gitlinks, sizes, encodings

    [Fact]
    public async Task A_symlinked_project_is_a_problem_naming_itAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(new Dictionary<string, string>(StringComparer.Ordinal), Token);
        RepositoryFiles.Link(repository, "src/a/a.csproj", "/etc/hostname");
        await RepositoryFiles.CommitAsync(repository, "change", Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(["src/a/a.csproj: a symbolic link is not read as file content"], result.Problems);
    }

    [Fact]
    public async Task A_gitlink_under_a_project_name_is_a_problem_naming_itAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(new Dictionary<string, string>(StringComparer.Ordinal), Token);
        await RepositoryFiles.StageAsync(repository, Token);
        await RepositoryFiles.StageGitlinkAsync(repository, "lib/lib.csproj", Token);
        await RepositoryFiles.CommitStagedAsync(repository, "change", Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(["lib/lib.csproj: a symbolic link is not read as file content"], result.Problems);
    }

    [Fact]
    public async Task A_symlinked_props_is_a_problem_naming_the_project_and_the_propsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(new Dictionary<string, string>(StringComparer.Ordinal) { ["a.csproj"] = Tf("net10.0") }, Token);
        RepositoryFiles.Link(repository, "Directory.Build.props", "/etc/hostname");
        await RepositoryFiles.CommitAsync(repository, "change", Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(["a.csproj: Directory.Build.props: a symbolic link is not read as file content"], result.Problems);
    }

    [Fact]
    public async Task A_symlinked_targets_is_a_problem_naming_the_project_and_the_targetsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(new Dictionary<string, string>(StringComparer.Ordinal) { ["a.csproj"] = Tf("net10.0") }, Token);
        RepositoryFiles.Link(repository, "Directory.Build.targets", "/etc/hostname");
        await RepositoryFiles.CommitAsync(repository, "change", Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(["a.csproj: Directory.Build.targets: a symbolic link is not read as file content"], result.Problems);
    }

    [Fact]
    public async Task A_project_over_the_size_cap_is_a_problem_with_its_size_and_the_limitAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(new Dictionary<string, string>(StringComparer.Ordinal), Token);
        RepositoryFiles.WriteBytes(repository, "src/a/a.csproj", [.. Enumerable.Repeat((byte)'a', 1_048_577)]);
        await RepositoryFiles.CommitAsync(repository, "change", Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["src/a/a.csproj: 1048577 bytes, over the limit of 1048576 bytes"], result.Problems);
    }

    [Fact]
    public async Task A_project_that_is_not_UTF_8_is_a_problem_and_not_decoded_with_replacementsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(new Dictionary<string, string>(StringComparer.Ordinal), Token);
        RepositoryFiles.WriteBytes(repository, "a.csproj", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Tf("net10.0"))]);
        await RepositoryFiles.CommitAsync(repository, "change", Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        string problem = Assert.Single(result.Problems);
        Assert.Contains("output is not valid UTF-8", problem, StringComparison.Ordinal);
    }

    // ---- unreadable XML and shapes at the head

    [Fact]
    public async Task A_DTD_in_a_project_or_a_props_is_a_problem_naming_the_file_that_has_itAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("a/a.csproj", "<!DOCTYPE Project><Project/>"),
            ("b/Directory.Build.props", "<!DOCTYPE Project><Project/>"),
            ("b/b.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["a/a.csproj: a DTD is not read", "b/Directory.Build.props: a DTD is not read"], result.Problems);
    }

    [Fact]
    public async Task A_document_nested_deeper_than_64_is_a_problem_naming_the_projectAsync()
    {
        string deep = string.Concat(Enumerable.Repeat("<A>", 70)) + string.Concat(Enumerable.Repeat("</A>", 70));
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", "<Project>" + deep + "</Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["a.csproj: nested deeper than 64"], result.Problems);
    }

    [Fact]
    public async Task Malformed_XML_in_a_project_is_a_problem_naming_the_projectAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", "<Project><PropertyGroup></Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        string problem = Assert.Single(result.Problems);
        Assert.StartsWith("a.csproj: not well-formed XML: ", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_import_after_the_value_is_a_problem_with_the_imports_lineAsync()
    {
        const string project = "<Project>\n<PropertyGroup>\n<TargetFramework>net8.0</TargetFramework>\n</PropertyGroup>\n<Import Project=\"x.targets\" />\n</Project>";
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("src/a/a.csproj", project));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            ["src/a/a.csproj: the Import at src/a/a.csproj:5 names x.targets, which is not a blob in the repository"],
            result.Problems);
    }

    [Fact]
    public async Task A_Choose_selecting_the_value_is_a_problem_at_the_head_tooAsync()
    {
        const string project = "<Project>\n<Choose>\n<When Condition=\"true\">\n<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>\n</When>\n</Choose>\n</Project>";
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", project));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["a.csproj: the TargetFramework 'net8.0' at a.csproj:4 carries a Condition"], result.Problems);
    }

    [Fact]
    public async Task A_property_expansion_bomb_in_the_props_is_refused_not_expandedAsync()
    {
        List<string> elements = ["<P0>x</P0>"];
        for (int i = 1; i <= 4; i++)
        {
            string reference = string.Create(CultureInfo.InvariantCulture, $"$(P{i - 1})");
            elements.Add(string.Create(CultureInfo.InvariantCulture, $"<P{i}>{string.Concat(Enumerable.Repeat(reference, 4))}</P{i}>"));
        }

        string props = "<Project>\n<PropertyGroup>\n" + string.Join('\n', elements) + "\n</PropertyGroup>\n</Project>";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", props),
            ("a.csproj", "<Project>\n<PropertyGroup>\n<TargetFramework>$(P4)</TargetFramework>\n</PropertyGroup>\n</Project>"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["a.csproj: the value '$(P4)' at a.csproj:3 expands past 256 references"], result.Problems);
    }

    // ---- the exclude globs

    [Fact]
    public async Task An_excluded_project_is_listed_by_path_and_is_not_read_even_when_unreadableAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("tests/x/fixtures/old.csproj", "this is not xml"),
            ("tests/y/fixtures/deep/older.csproj", Tf("net6.0")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository, "tests/**/fixtures/**");

        Assert.Empty(result.Problems);
        Assert.Equal(["tests/x/fixtures/old.csproj", "tests/y/fixtures/deep/older.csproj"], result.Excluded);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task The_excluded_paths_are_sorted_ordinallyAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("b/f.csproj", Tf("net6.0")), ("B/f.csproj", Tf("net6.0")), ("a/f.csproj", Tf("net6.0")));

        HeadProjectsResult result = await ReadAsync(repository, "**");

        Assert.Equal(["B/f.csproj", "a/f.csproj", "b/f.csproj"], result.Excluded);
        Assert.Empty(result.Projects);
    }

    [Theory]
    [InlineData("tests/**/f.csproj", "tests/f.csproj", true)]
    [InlineData("tests/**/f.csproj", "tests/a/b/f.csproj", true)]
    [InlineData("tests/**/f.csproj", "src/tests/f.csproj", false)]
    [InlineData("**/f.csproj", "f.csproj", true)]
    [InlineData("**/f.csproj", "a/b/f.csproj", true)]
    [InlineData("**", "a/b/f.csproj", true)]
    [InlineData("src/*/a.csproj", "src/x/a.csproj", true)]
    [InlineData("src/*/a.csproj", "src/x/y/a.csproj", false)]
    [InlineData("src/*.csproj", "src/a/a.csproj", false)]
    [InlineData("src/*.csproj", "src/a.csproj", true)]
    [InlineData("src/a*.csproj", "src/abc.csproj", true)]
    [InlineData("src/*b*.csproj", "src/abc.csproj", true)]
    [InlineData("src/*b*.csproj", "src/ac.csproj", false)]
    [InlineData("src/?.csproj", "src/a.csproj", true)]
    [InlineData("src/?.csproj", "src/ab.csproj", false)]
    [InlineData("src/a.csproj", "src/a.csproj", true)]
    [InlineData("SRC/a.csproj", "src/a.csproj", false)]
    [InlineData("src", "src/a.csproj", false)]
    [InlineData("src/a.csproj/**", "src/a.csproj", true)]
    [InlineData("", "src/a.csproj", false)]
    public async Task The_exclude_glob_matches_whole_path_segments_ordinally_Async(string glob, string path, bool excluded)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, (path, Tf("net6.0")));

        HeadProjectsResult result = await ReadAsync(repository, glob);

        string[] matched = excluded ? [path] : [];
        string[] read = excluded ? [] : [path];
        Assert.Equal(matched, result.Excluded);
        Assert.Equal(read, Paths(result));
    }

    [Fact]
    public async Task Any_glob_of_the_list_excludes_and_a_glob_that_matches_nothing_excludes_nothingAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a/a.csproj", Tf("net6.0")), ("b/b.csproj", Tf("net6.0")), ("c/c.csproj", Tf("net6.0")));

        HeadProjectsResult result = await ReadAsync(repository, "nothing/**", "a/*", "b/b.csproj");

        Assert.Equal(["a/a.csproj", "b/b.csproj"], result.Excluded);
        Assert.Equal(["c/c.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_glob_of_many_stars_over_a_long_path_ends_without_blowing_upAsync()
    {
        string name = $"{new string('a', 150)}.csproj";
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, (name, Tf("net6.0")));

        HeadProjectsResult result = await ReadAsync(repository, string.Concat(Enumerable.Repeat("*a", 60)) + "b");

        Assert.Empty(result.Excluded);
        Assert.Equal([name], Paths(result));
    }

    // ---- the exclude globs cover the solutions and the projects they list

    [Fact]
    public async Task A_solution_a_glob_matches_is_not_read_and_its_path_is_the_excluded_oneAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.sln", Sln(@"src\missing\missing.csproj")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository, "app.sln");

        Assert.Empty(result.Problems);
        Assert.Equal(["app.sln"], result.Excluded);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_sln_a_glob_matches_is_not_read_and_its_listing_is_not_checkedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.sln", Sln(@"src\missing\missing.csproj")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult matched = await ReadAsync(repository, "app.sln");
        HeadProjectsResult unmatched = await ReadAsync(repository);

        Assert.Empty(matched.Problems);
        Assert.Equal(["app.sln"], matched.Excluded);
        Assert.Equal(["app.sln: lists 'src/missing/missing.csproj', which is not a blob in the repository"], unmatched.Problems);
        Assert.Empty(unmatched.Excluded);
        Assert.Equal(["src/a/a.csproj"], Paths(unmatched));
    }

    [Fact]
    public async Task A_solution_a_glob_matches_is_not_read_even_when_it_would_not_read_wholeAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.sln", "nothing"),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult refused = await ReadAsync(repository);
        HeadProjectsResult matched = await ReadAsync(repository, "app.sln");

        Assert.Equal(["app.sln: not a Visual Studio solution"], refused.Problems);
        Assert.Empty(matched.Problems);
        Assert.Equal(["app.sln"], matched.Excluded);
        Assert.Equal(["src/a/a.csproj"], Paths(matched));
    }

    [Fact]
    public async Task A_slnx_a_glob_matches_is_not_read_and_its_path_is_the_excluded_oneAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.slnx", Slnx("<Project Path=\"src/missing/missing.csproj\" />")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult matched = await ReadAsync(repository, "app.slnx");
        HeadProjectsResult unmatched = await ReadAsync(repository);

        Assert.Empty(matched.Problems);
        Assert.Equal(["app.slnx"], matched.Excluded);
        Assert.Equal(["app.slnx: lists 'src/missing/missing.csproj', which is not a blob in the repository"], unmatched.Problems);
        Assert.Empty(unmatched.Excluded);
    }

    [Fact]
    public async Task A_listed_project_a_glob_matches_is_skipped_and_the_others_keep_their_refusalAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.sln", Sln(@"src\missing\missing.csproj", @"src\other\other.csproj", @"src\a\a.csproj")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository, "src/missing/**", "src/a/**");

        Assert.Equal(["app.sln: lists 'src/other/other.csproj', which is not a blob in the repository"], result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/missing/missing.csproj"], result.Excluded);
        Assert.Equal(["src/b/b.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_listed_path_a_glob_matches_is_skipped_though_the_tree_carries_no_blob_of_itAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.slnx", Slnx("<Project Path=\"src/a\" />")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult refused = await ReadAsync(repository);
        HeadProjectsResult skipped = await ReadAsync(repository, "src/a");

        Assert.Equal(["app.slnx: lists 'src/a', which is not a blob in the repository"], refused.Problems);
        Assert.Empty(refused.Excluded);
        Assert.Empty(skipped.Problems);
        Assert.Equal(["src/a"], skipped.Excluded);
        Assert.Equal(["src/a/a.csproj"], Paths(skipped));
    }

    [Fact]
    public async Task A_tracked_project_a_solution_lists_and_a_glob_matches_is_excluded_onceAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.sln", Sln(@"src\a\a.csproj")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository, "src/a/**");

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], result.Excluded);
        Assert.Empty(Paths(result));
    }

    [Fact]
    public async Task The_excluded_paths_of_the_solutions_and_the_projects_are_one_sorted_listAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.sln", Sln(@"src\a\a.csproj")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository, "app.sln", "src/**");

        Assert.Empty(result.Problems);
        Assert.Equal(["app.sln", "src/a/a.csproj", "src/b/b.csproj"], result.Excluded);
        Assert.Empty(Paths(result));
    }

    [Fact]
    public async Task An_empty_glob_list_excludes_nothing_not_even_a_solutionAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.sln", Sln(@"src\a\a.csproj", @"src\missing\missing.csproj")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository, []);

        Assert.Equal(["app.sln: lists 'src/missing/missing.csproj', which is not a blob in the repository"], result.Problems);
        Assert.Empty(result.Excluded);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    // ---- the excluded list is capped in count and in line length (review 967 M1)

    // The head at the cap of tracked projects (ten thousand) with one hundred
    // more paths the solution lists and the tree carries: the excluded list
    // holds ten thousand paths and the hundred past the cap are withheld, not
    // stored — the flag says that more were withheld, not how many. The
    // hundred are blobs of the tree and not projects, so they cost the head
    // no project of its own cap and are no problem when the globs leave them
    // alone.
    private static IReadOnlyDictionary<string, string> ManyExcludedFiles(int projects, int listed)
    {
        Dictionary<string, string> files = [with(StringComparer.Ordinal)];
        for (int i = 0; i < projects; i++)
        {
            string name = "p" + i.ToString("D5", CultureInfo.InvariantCulture);
            files[$"src/{name}.csproj"] = Tf("net10.0");
        }

        List<string> elements = [];
        for (int i = 0; i < listed; i++)
        {
            string name = "e" + i.ToString("D5", CultureInfo.InvariantCulture);
            files[$"extra/{name}.txt"] = "text";
            elements.Add($"<Project Path=\"extra/{name}.txt\" />");
        }

        files["app.slnx"] = Slnx([.. elements]);
        return files;
    }

    [Fact]
    public async Task Past_the_cap_of_the_excluded_list_the_paths_are_withheld_and_not_storedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(ManyExcludedFiles(10_000, 100), Token);

        HeadProjectsResult result = await ReadAsync(repository, "src/**", "extra/**");

        Assert.Empty(result.Problems);
        Assert.Empty(result.Projects);
        Assert.Equal(10_000, result.Excluded.Count);
        // The flag, not a count: the walk knows that more paths were withheld, not how many.
        Assert.True(result.ExcludedWithheld);
        Assert.Contains("extra/e00000.txt", result.Excluded, StringComparer.Ordinal);
        Assert.Contains("src/p00000.csproj", result.Excluded, StringComparer.Ordinal);
        Assert.Contains("src/p09899.csproj", result.Excluded, StringComparer.Ordinal);
        Assert.DoesNotContain("src/p09900.csproj", result.Excluded, StringComparer.Ordinal);
        Assert.DoesNotContain("src/p09999.csproj", result.Excluded, StringComparer.Ordinal);
    }

    [Fact]
    public async Task The_closing_line_of_the_excluded_paths_is_a_flag_and_names_no_countAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(ManyExcludedFiles(10_000, 100), Token);

        HeadProjectsResult result = await ReadAsync(repository, "src/**", "extra/**");

        IReadOnlyList<NotCheckedRule> lines = TfmPlatform.NotCheckedOf(new TfmVerdict([], []), result.Excluded, result.ExcludedWithheld, []);

        // A hundred of the ten thousand stored paths are listed and the rest are not: the closing line is the flag,
        // like the problem log's, and names no count a reader could check.
        Assert.Equal(101, lines.Count);
        Assert.Equal("extra/e00000.txt: excluded by deps.tfm.excludeProjects", lines[0].Reason);
        Assert.Equal("and more excluded paths not listed", lines[100].Reason);
        Assert.DoesNotContain(lines[100].Reason, c => char.IsDigit(c));
    }

    [Fact]
    public async Task A_path_both_walks_exclude_is_one_entry_and_nothing_is_withheldAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.slnx", Slnx("<Project Path=\"src/a/a.csproj\" />")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository, "src/**");

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], result.Excluded);
        Assert.False(result.ExcludedWithheld);
        Assert.Empty(result.Projects);
    }

    [Fact]
    public async Task A_path_that_arrives_twice_within_the_cap_consumes_one_slotAsync()
    {
        // The solution lists two projects and the walk of the tracked projects reaches them both: every path arrives
        // twice, once from the solution and once from the walk. The list holds each of them once — a repeat of a stored
        // path consumes no slot — and the flag stays unset, for every distinct path was stored.
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("app.slnx", Slnx("<Project Path=\"src/a/a.csproj\" />", "<Project Path=\"src/b/b.csproj\" />")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository, "src/**");

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], result.Excluded);
        Assert.False(result.ExcludedWithheld);
    }

    // A head whose solution lists every tracked project and whose globs
    // exclude them all: every path arrives twice, once from the solution
    // and once from the walk of the tracked projects. The extra paths the
    // solution lists are blobs of the tree and not projects, so they cost
    // the head no project of its own cap.
    private static IReadOnlyDictionary<string, string> SolutionOfEveryProjectFiles(int projects, int extra)
    {
        Dictionary<string, string> files = [with(StringComparer.Ordinal)];
        List<string> elements = [];
        for (int i = 0; i < projects; i++)
        {
            string name = "p" + i.ToString("D5", CultureInfo.InvariantCulture);
            files[$"src/{name}.csproj"] = Tf("net10.0");
            elements.Add($"<Project Path=\"src/{name}.csproj\" />");
        }

        for (int i = 0; i < extra; i++)
        {
            string name = "e" + i.ToString("D5", CultureInfo.InvariantCulture);
            files[$"extra/{name}.txt"] = "text";
            elements.Add($"<Project Path=\"extra/{name}.txt\" />");
        }

        files["app.slnx"] = Slnx([.. elements]);
        return files;
    }

    [Fact]
    public async Task A_path_that_arrives_twice_past_the_cap_is_not_counted_twiceAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(SolutionOfEveryProjectFiles(10_000, 0), Token);

        HeadProjectsResult result = await ReadAsync(repository, "src/**");

        Assert.Empty(result.Problems);
        Assert.Equal(10_000, result.Excluded.Count);
        // The ten thousand arrivals past the cap are the ten thousand paths the list already holds: a repeat of a
        // stored path consumes no slot and sets no flag, so the flag stays unset — every distinct path was stored.
        Assert.False(result.ExcludedWithheld);
    }

    [Fact]
    public async Task The_closing_line_counts_no_arrivals_and_a_path_that_arrived_twice_is_named_onceAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(SolutionOfEveryProjectFiles(10_000, 100), Token);

        HeadProjectsResult result = await ReadAsync(repository, "src/**", "extra/**");

        IReadOnlyList<NotCheckedRule> lines = TfmPlatform.NotCheckedOf(new TfmVerdict([], []), result.Excluded, result.ExcludedWithheld, []);

        // The head excluded ten thousand paths and the report lists a hundred of them: the closing line is the flag,
        // like the problem log's, and names no count. Every path of the solution's ten thousand projects arrived
        // twice, once from the solution and once from the walk of the tracked projects, and no arrival is counted
        // twice: the list holds the ten thousand distinct paths and the hundred extra ones the list will never carry
        // are the ones the flag speaks of.
        Assert.Equal(10_000, result.Excluded.Count);
        Assert.True(result.ExcludedWithheld);
        Assert.Contains("src/p09999.csproj", result.Excluded, StringComparer.Ordinal);
        Assert.DoesNotContain("extra/e00000.txt", result.Excluded, StringComparer.Ordinal);
        Assert.Equal(101, lines.Count);
        Assert.Equal("src/p00000.csproj: excluded by deps.tfm.excludeProjects", lines[0].Reason);
        Assert.Equal("and more excluded paths not listed", lines[100].Reason);
        Assert.DoesNotContain(lines[100].Reason, c => char.IsDigit(c));
    }

    [Fact]
    public async Task An_excluded_path_past_the_quoted_cap_is_cut_when_it_is_collectedAsync()
    {
        string directory = new('d', 120);
        string path = $"{directory}/p.csproj";
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, (path, Tf("net6.0")));

        HeadProjectsResult result = await ReadAsync(repository, "**");

        Assert.Empty(result.Problems);
        string excluded = Assert.Single(result.Excluded);
        Assert.Equal(path[..79] + "…", excluded);
        Assert.Equal(80, excluded.Length);
        Assert.DoesNotContain(path, excluded, StringComparison.Ordinal);
    }

    // ---- the XML files MSBuild imports around a project must import nothing (d09o, review 1.4 item 2)

    private const string ImportsNothingRead = "imports a file the gate does not read";

    private const string NamesNoBlob = "which is not a blob in the repository";

    [Theory]
    [InlineData("Directory.Build.targets", "<Project>\n<Import Project=\"x.targets\" />\n</Project>", "the Import", 2, "names x.targets, " + NamesNoBlob)]
    [InlineData("Directory.Build.targets", "<Project>\n<Sdk Name=\"Some.Sdk\" />\n</Project>", "the Sdk 'Some.Sdk'", 2, ImportsNothingRead)]
    [InlineData("Directory.Build.targets", "<Project>\n<Import Sdk=\"Some.Sdk\" Project=\"Sdk.targets\" />\n</Project>", "the Import", 2, ImportsNothingRead)]
    [InlineData("Directory.Build.targets", "<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>", "the Sdk 'Microsoft.NET.Sdk'", 1, ImportsNothingRead)]
    [InlineData("Directory.Build.targets", "<Project Sdk=\"A.Sdk/1.0;B.Sdk\">\n</Project>", "the Sdk 'A.Sdk'", 1, ImportsNothingRead)]
    [InlineData("Directory.Packages.props", "<Project>\n<ItemGroup />\n<Import Project=\"y.props\" />\n</Project>", "the Import", 3, "names y.props, " + NamesNoBlob)]
    [InlineData("Directory.Packages.props", "<Project Sdk=\"Some.Sdk\" />", "the Sdk 'Some.Sdk'", 1, ImportsNothingRead)]
    [InlineData("src/a/obj/a.csproj.nuget.g.props", "<Project>\n<Import Project=\"y.props\" />\n</Project>", "the Import", 2, "names y.props, " + NamesNoBlob)]
    [InlineData("src/a/obj/a.csproj.nuget.g.targets", "<Project>\n<Import Project=\"y.targets\" />\n</Project>", "the Import", 2, "names y.targets, " + NamesNoBlob)]
    [InlineData("src/a/a.csproj.user", "<Project>\n<Import Project=\"y.props\" />\n</Project>", "the Import", 2, "names y.props, " + NamesNoBlob)]
    public async Task An_import_or_an_Sdk_in_a_file_MSBuild_imports_is_a_problem_naming_project_file_and_lineAsync(string file, string text, string what, int line, string tail)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, (file, text), ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal([$"src/a/a.csproj: {what} at {At(file, line)} {tail}"], result.Problems);
    }

    [Fact]
    public async Task A_file_with_an_Import_and_an_Sdk_is_one_problem_naming_the_ImportAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project Sdk=\"Some.Sdk\">\n<Import Project=\"$(MSBuildProjectDirectory)/x.targets\" />\n</Project>"),
            ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["a.csproj: the Import at Directory.Build.targets:2 " + ImportsNothingRead], result.Problems);
    }

    [Fact]
    public async Task A_file_with_a_literal_Import_and_an_Sdk_is_the_Sdk_offender_and_the_import_is_followedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project Sdk=\"Some.Sdk\">\n<Import Project=\"x.targets\" />\n</Project>"),
            ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            [
                "a.csproj: the Sdk 'Some.Sdk' at Directory.Build.targets:1 " + ImportsNothingRead,
                "a.csproj: the Import at Directory.Build.targets:2 names x.targets, " + NamesNoBlob,
            ],
            result.Problems);
    }

    // Review r45, m1: the walk reads the NEAREST ancestor's
    // `Directory.Build.targets` alone — the root's copy stands farther
    // up, MSBuild never imports it for this project, and its import is
    // no problem of the project's.
    [Fact]
    public async Task Each_file_that_imports_is_one_problem_for_the_project_in_the_order_MSBuild_evaluates_themAsync()
    {
        const string import = "<Project>\n<Import Project=\"x.props\" />\n</Project>";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", import),
            ("src/Directory.Build.targets", import),
            ("Directory.Packages.props", import),
            ("src/a/obj/a.csproj.g.props", import),
            ("src/a/a.csproj.user", import),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                "src/a/a.csproj: the Import at src/a/obj/a.csproj.g.props:2 names x.props, " + NamesNoBlob,
                "src/a/a.csproj: the Import at src/a/a.csproj.user:2 names x.props, " + NamesNoBlob,
                "src/a/a.csproj: the Import at Directory.Packages.props:2 names x.props, " + NamesNoBlob,
                "src/a/a.csproj: the Import at src/Directory.Build.targets:2 names x.props, " + NamesNoBlob,
            ],
            result.Problems);
    }

    [Fact]
    public async Task A_shared_file_that_imports_is_a_problem_for_every_project_that_it_reachesAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project>\n<Import Project=\"x.targets\" />\n</Project>"),
            ("a/a.csproj", Tf("net10.0")),
            ("b/b.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            [
                "a/a.csproj: the Import at Directory.Build.targets:2 names x.targets, " + NamesNoBlob,
                "b/b.csproj: the Import at Directory.Build.targets:2 names x.targets, " + NamesNoBlob,
            ],
            result.Problems);
    }

    [Theory]
    [InlineData("Directory.Build.targets", "<Project>\n<Target Name=\"Hello\">\n<Message Text=\"hi\" />\n</Target>\n</Project>")]
    [InlineData("Directory.Packages.props", "<Project>\n<PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>\n<ItemGroup><PackageVersion Include=\"Foo\" Version=\"1.0.0\" /></ItemGroup>\n</Project>")]
    [InlineData("src/a/obj/a.csproj.nuget.g.props", "<Project>\n<PropertyGroup><NuGetPackageRoot>/x/</NuGetPackageRoot></PropertyGroup>\n</Project>")]
    [InlineData("src/a/a.csproj.user", "<Project>\n<PropertyGroup><Foo>1</Foo></PropertyGroup>\n</Project>")]
    public async Task A_file_MSBuild_imports_that_imports_nothing_and_mentions_nothing_is_no_problemAsync(string file, string text)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, (file, text), ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_file_that_imports_and_mentions_the_property_is_two_problemsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project>\n<Import Project=\"x.targets\" />\n<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>\n</Project>"),
            ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                "a.csproj: 'Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks",
                "a.csproj: the Import at Directory.Build.targets:2 names x.targets, " + NamesNoBlob,
            ],
            result.Problems);
    }

    [Fact]
    public async Task A_targets_that_is_not_well_formed_is_a_problem_naming_the_project_and_the_fileAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.targets", "<Project><Target></Project>"), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        string problem = Assert.Single(result.Problems);
        Assert.StartsWith("a.csproj: Directory.Build.targets: not well-formed XML: ", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_DTD_in_a_file_MSBuild_imports_is_a_problem_naming_the_project_and_the_fileAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Packages.props", "<!DOCTYPE Project><Project/>"),
            ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["a.csproj: Directory.Packages.props: a DTD is not read"], result.Problems);
        Assert.Empty(result.Projects);
    }

    // ---- the response file

    private const string IncludesNothingRead = "includes a file the gate does not read";

    [Theory]
    [InlineData("-nologo\n@other.rsp\n", 2)]
    [InlineData("@first.rsp", 1)]
    [InlineData("-nologo\n   @other.rsp", 2)]
    [InlineData("-nologo\n\t@other.rsp\n", 2)]
    [InlineData("-nologo\r\n@other.rsp\r\n", 2)]
    [InlineData("-nologo\n@a.rsp\n@b.rsp", 2)]
    [InlineData("# c\r@other.rsp", 2)]
    public async Task An_rsp_line_that_starts_with_an_at_sign_includes_another_response_file_and_is_a_problemAsync(string text, int line)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.rsp", text), ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the response-file include at {At("Directory.Build.rsp", line)} {IncludesNothingRead}"],
            result.Problems);
    }

    [Theory]
    [InlineData("-nologo\n-p:Owner=me@example.com\n")]
    [InlineData("-nologo\n-p:Owner=@x\n")]
    public async Task An_at_sign_inside_an_rsp_line_is_no_includeAsync(string text)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.rsp", text), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["a.csproj"], Paths(result));
    }

    [Fact]
    public async Task An_rsp_that_includes_and_passes_the_property_is_two_problemsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.rsp", "@x.rsp\n-p:TargetFramework=net8.0"),
            ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            [
                "a.csproj: 'Directory.Build.rsp' mentions TargetFramework, so it may set the target frameworks",
                "a.csproj: the response-file include at Directory.Build.rsp:1 " + IncludesNothingRead,
            ],
            result.Problems);
    }

    [Fact]
    public async Task Each_rsp_above_the_project_that_includes_is_one_problem_nearest_firstAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.rsp", "@root.rsp"),
            ("src/a/Directory.Build.rsp", "-nologo\n@near.rsp"),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            [
                "src/a/a.csproj: the response-file include at src/a/Directory.Build.rsp:2 " + IncludesNothingRead,
                "src/a/a.csproj: the response-file include at Directory.Build.rsp:1 " + IncludesNothingRead,
            ],
            result.Problems);
    }

    // ---- a framework override or an import hook written outside an evaluated group (d09o, review 1.4 item 1)

    [Theory]
    [InlineData("<Target Name=\"T\">\n<PropertyGroup>\n<TargetFrameworkIdentifier>x</TargetFrameworkIdentifier>\n</PropertyGroup>\n</Target>", "TargetFrameworkIdentifier", "x", 5)]
    [InlineData("<ProjectExtensions>\n<ImportDirectoryBuildProps>false</ImportDirectoryBuildProps>\n</ProjectExtensions>", "ImportDirectoryBuildProps", "false", 4)]
    [InlineData("<ItemGroup>\n<Compile Include=\"a.cs\">\n<TargetFrameworkMoniker>m</TargetFrameworkMoniker>\n</Compile>\n</ItemGroup>", "TargetFrameworkMoniker", "m", 5)]
    public async Task A_watched_property_outside_an_evaluated_group_is_a_problem_naming_value_file_and_lineAsync(string shape, string name, string value, int line)
    {
        string project = "<Project>\n<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>\n" + shape + "\n</Project>";
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("src/a/a.csproj", project));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: sets {name} '{value}' at {At("src/a/a.csproj", line)} outside a project PropertyGroup"],
            result.Problems);
    }

    [Fact]
    public async Task A_watched_property_outside_an_evaluated_group_of_the_props_names_the_propsAsync()
    {
        const string props = "<Project>\n<ProjectExtensions>\n<DirectoryBuildTargetsPath>x</DirectoryBuildTargetsPath>\n</ProjectExtensions>\n</Project>";
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.props", props), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            ["a.csproj: sets DirectoryBuildTargetsPath 'x' at Directory.Build.props:3 outside a project PropertyGroup"],
            result.Problems);
    }

    // ---- the obj/ directory in another case (d09o, review 1.4 item 3)

    private const string ObjInAnotherCase = "the obj directory in a different case; rename it to ";

    [Theory]
    [InlineData("OBJ")]
    [InlineData("Obj")]
    [InlineData("oBj")]
    public async Task An_obj_directory_in_another_case_under_the_project_is_a_problem_naming_the_file_and_the_renameAsync(string directory)
    {
        string file = $"src/a/{directory}/a.csproj.nuget.g.props";
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, (file, "<Project />"), ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal([$"{file}: {ObjInAnotherCase}src/a/obj/a.csproj.nuget.g.props"], result.Problems);
    }

    [Fact]
    public async Task Each_file_of_an_obj_in_another_case_is_a_problem_after_the_build_files_and_the_project_is_not_readAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("directory.build.props", Tf("net9.0")),
            ("src/a/OBJ/z.props", "<Project />"),
            ("src/a/Obj/a.props", "<Project>TargetFramework</Project>"),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                "directory.build.props: " + DifferentCase + "Directory.Build.props",
                "src/a/Obj/a.props: " + ObjInAnotherCase + "src/a/obj/a.props",
                "src/a/OBJ/z.props: " + ObjInAnotherCase + "src/a/obj/z.props",
            ],
            result.Problems);
    }

    [Fact]
    public async Task An_obj_in_another_case_under_one_project_leaves_the_other_projects_readAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/obj/a.csproj.nuget.g.props", "<Project />"),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/OBJ/b.csproj.nuget.g.props", "<Project />"),
            ("src/b/b.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["src/a/a.csproj"], Paths(result));
        Assert.Equal(["src/b/OBJ/b.csproj.nuget.g.props: " + ObjInAnotherCase + "src/b/obj/b.csproj.nuget.g.props"], result.Problems);
    }

    [Fact]
    public async Task The_exact_obj_directory_is_read_and_a_file_that_mentions_the_property_is_a_problemAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/obj/a.csproj.nuget.g.props", "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'src/a/obj/a.csproj.nuget.g.props' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    // ---- shared files are read for every project and the answer is the file's own

    [Fact]
    public async Task A_symlinked_shared_file_is_a_problem_for_every_project_that_it_reachesAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["a/a.csproj"] = Tf("net10.0"), ["b/b.csproj"] = Tf("net10.0") },
            Token);
        RepositoryFiles.Link(repository, "Directory.Build.targets", "/etc/hostname");
        await RepositoryFiles.CommitAsync(repository, "change", Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                "a/a.csproj: Directory.Build.targets: a symbolic link is not read as file content",
                "b/b.csproj: Directory.Build.targets: a symbolic link is not read as file content",
            ],
            result.Problems);
    }

    // ---- submodules are listed and not checked (review 1.4 item 9)

    [Fact]
    public async Task A_gitlink_is_listed_as_a_submodule_in_path_orderAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net10.0")));
        await RepositoryFiles.StageAsync(repository, Token);
        await RepositoryFiles.StageGitlinkAsync(repository, "sub", Token);
        await RepositoryFiles.StageGitlinkAsync(repository, "lib/x", Token);
        await RepositoryFiles.CommitStagedAsync(repository, "change", Token);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["lib/x", "sub"], result.Submodules);
        Assert.Empty(result.Problems);
    }

    // ---- a read build file that sets a watched name (d09r, review 1.4 item 1)

    private const string WatchedTail = "may set the target frameworks or change the files MSBuild imports";

    private static string Group(string name) => $"<Project>\n<PropertyGroup>\n<{name}>x</{name}>\n</PropertyGroup>\n</Project>";

    [Theory]
    [InlineData("Directory.Build.targets", "CustomAfterMicrosoftCommonTargets")]
    [InlineData("Directory.Build.targets", "customaftermicrosoftcommontargets")]
    [InlineData("Directory.Build.targets", "ImportDirectoryBuildProps")]
    [InlineData("Directory.Packages.props", "BaseIntermediateOutputPath")]
    [InlineData("Directory.Packages.props", "DirectoryPackagesPropsPath")]
    [InlineData("src/a/obj/a.csproj.g.props", "MSBuildProjectExtensionsPath")]
    [InlineData("src/a/obj/a.csproj.nuget.g.targets", "CustomBeforeMicrosoftCommonTargets")]
    [InlineData("src/a/a.csproj.user", "ImportDirectoryBuildTargets")]
    public async Task A_read_build_file_that_sets_a_watched_name_is_a_problem_naming_project_file_and_lineAsync(string file, string name)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, (file, Group(name)), ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal([$"src/a/a.csproj: the property '{name}' at {At(file, 3)} {WatchedTail}"], result.Problems);
    }

    [Fact]
    public async Task A_watched_name_in_a_conditioned_group_of_a_read_build_file_is_a_problem_tooAsync()
    {
        const string targets = "<Project>\n<PropertyGroup Condition=\"'$(X)' == '1'\">\n<CustomAfterMicrosoftCommonTargets>x</CustomAfterMicrosoftCommonTargets>\n</PropertyGroup>\n</Project>";
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.targets", targets), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal([$"a.csproj: the property 'CustomAfterMicrosoftCommonTargets' at Directory.Build.targets:3 {WatchedTail}"], result.Problems);
    }

    [Theory]
    [InlineData("<Target Name=\"T\">\n<PropertyGroup>\n<BaseIntermediateOutputPath>x</BaseIntermediateOutputPath>\n</PropertyGroup>\n</Target>", "BaseIntermediateOutputPath", 4)]
    [InlineData("<ProjectExtensions>\n<ImportDirectoryBuildProps>false</ImportDirectoryBuildProps>\n</ProjectExtensions>", "ImportDirectoryBuildProps", 3)]
    [InlineData("<ItemGroup>\n<Compile Include=\"a.cs\">\n<CustomAfterMicrosoftCommonTargets>m</CustomAfterMicrosoftCommonTargets>\n</Compile>\n</ItemGroup>", "CustomAfterMicrosoftCommonTargets", 4)]
    public async Task A_stray_watched_name_in_a_read_build_file_is_a_problem_naming_project_file_and_lineAsync(string shape, string name, int line)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project>\n" + shape + "\n</Project>"),
            ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal([$"a.csproj: the property '{name}' at {At("Directory.Build.targets", line)} {WatchedTail}"], result.Problems);
    }

    [Fact]
    public async Task The_earlier_of_a_stray_and_an_evaluated_watched_name_is_the_one_problemAsync()
    {
        const string strayFirst = "<Project>\n<ProjectExtensions>\n<ImportDirectoryBuildProps>x</ImportDirectoryBuildProps>\n</ProjectExtensions>\n<PropertyGroup>\n<CustomAfterMicrosoftCommonTargets>y</CustomAfterMicrosoftCommonTargets>\n</PropertyGroup>\n</Project>";
        const string groupFirst = "<Project>\n<PropertyGroup>\n<CustomAfterMicrosoftCommonTargets>y</CustomAfterMicrosoftCommonTargets>\n</PropertyGroup>\n<ProjectExtensions>\n<ImportDirectoryBuildProps>x</ImportDirectoryBuildProps>\n</ProjectExtensions>\n</Project>";
        using TempRepository stray = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.targets", strayFirst), ("a.csproj", Tf("net10.0")));
        using TempRepository group = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.targets", groupFirst), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult strayResult = await ReadAsync(stray);
        HeadProjectsResult groupResult = await ReadAsync(group);

        Assert.Equal([$"a.csproj: the property 'ImportDirectoryBuildProps' at Directory.Build.targets:3 {WatchedTail}"], strayResult.Problems);
        Assert.Equal([$"a.csproj: the property 'CustomAfterMicrosoftCommonTargets' at Directory.Build.targets:3 {WatchedTail}"], groupResult.Problems);
    }

    [Fact]
    public async Task A_watched_name_that_overrides_the_moniker_in_a_read_build_file_is_the_property_aloneAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.targets", Group("TargetFrameworkVersion")), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            [
                $"a.csproj: the property 'TargetFrameworkVersion' at Directory.Build.targets:3 {WatchedTail}",
            ],
            result.Problems);
    }

    [Fact]
    public async Task An_ancestor_targets_that_sets_a_watched_name_is_named_by_its_own_pathAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/Directory.Build.targets", Group("CustomAfterMicrosoftCommonTargets")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal([$"src/a/a.csproj: the property 'CustomAfterMicrosoftCommonTargets' at src/Directory.Build.targets:3 {WatchedTail}"], result.Problems);
    }

    [Fact]
    public async Task Only_the_nearest_packages_file_is_read_for_a_watched_nameAsync()
    {
        using TempRepository farther = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Packages.props", Group("BaseIntermediateOutputPath")),
            ("src/Directory.Packages.props", "<Project />"),
            ("src/a/a.csproj", Tf("net10.0")));
        using TempRepository nearer = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Packages.props", "<Project />"),
            ("src/Directory.Packages.props", Group("BaseIntermediateOutputPath")),
            ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult fartherResult = await ReadAsync(farther);
        HeadProjectsResult nearerResult = await ReadAsync(nearer);

        Assert.Empty(fartherResult.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(fartherResult));
        Assert.Equal([$"src/a/a.csproj: the property 'BaseIntermediateOutputPath' at src/Directory.Packages.props:3 {WatchedTail}"], nearerResult.Problems);
    }

    // ---- the response file sets a property (d09r, review 1.4 item 1)

    private const string RspWillNotParse = "will not parse, so it may set the target frameworks or change the files MSBuild imports";

    [Theory]
    [InlineData("-p:CustomAfterMicrosoftCommonTargets=x", "CustomAfterMicrosoftCommonTargets", 1)]
    [InlineData("-P:CustomAfterMicrosoftCommonTargets=x", "CustomAfterMicrosoftCommonTargets", 1)]
    [InlineData("/p:BaseIntermediateOutputPath=obj2/", "BaseIntermediateOutputPath", 1)]
    [InlineData("/P:BaseIntermediateOutputPath=obj2/", "BaseIntermediateOutputPath", 1)]
    [InlineData("-property:MSBuildProjectExtensionsPath=x", "MSBuildProjectExtensionsPath", 1)]
    [InlineData("-PROPERTY:MSBuildProjectExtensionsPath=x", "MSBuildProjectExtensionsPath", 1)]
    [InlineData("/property:ImportDirectoryBuildProps=false", "ImportDirectoryBuildProps", 1)]
    [InlineData("/Property:ImportDirectoryBuildProps=false", "ImportDirectoryBuildProps", 1)]
    [InlineData("-p:customaftermicrosoftcommonprops=x", "customaftermicrosoftcommonprops", 1)]
    [InlineData("-nologo\n-p:DirectoryBuildPropsPath=x", "DirectoryBuildPropsPath", 2)]
    [InlineData("-nologo -p:CustomBeforeMicrosoftCommonTargets=x", "CustomBeforeMicrosoftCommonTargets", 1)]
    [InlineData("-p:Owner=me -p:ImportDirectoryBuildTargets=false", "ImportDirectoryBuildTargets", 1)]
    [InlineData("   -p:DirectoryPackagesPropsPath=x", "DirectoryPackagesPropsPath", 1)]
    [InlineData("-nologo\r\n-p:ImportDirectoryPackagesProps=false\r\n", "ImportDirectoryPackagesProps", 2)]
    [InlineData("\"-p:BaseIntermediateOutputPath=x\"", "BaseIntermediateOutputPath", 1)]
    [InlineData("-p:\"BaseIntermediateOutputPath\"=x", "BaseIntermediateOutputPath", 1)]
    [InlineData("-p:Owner=1;CustomAfterMicrosoftCommonTargets=x", "CustomAfterMicrosoftCommonTargets", 1)]
    [InlineData("-p:Owner=1,BaseIntermediateOutputPath=x", "BaseIntermediateOutputPath", 1)]
    [InlineData("--p:CustomAfterMicrosoftCommonTargets=x", "CustomAfterMicrosoftCommonTargets", 1)]
    [InlineData("-rp:BaseIntermediateOutputPath=x", "BaseIntermediateOutputPath", 1)]
    [InlineData("/restoreProperty:MSBuildProjectExtensionsPath=x", "MSBuildProjectExtensionsPath", 1)]
    [InlineData("-m \"-p:BaseIntermediateOutputPath=x\"", "BaseIntermediateOutputPath", 1)]
    [InlineData("# comment\r-p:CustomAfterMicrosoftCommonTargets=x", "CustomAfterMicrosoftCommonTargets", 2)]
    [InlineData("-nologo\r\n-p:BaseIntermediateOutputPath=x", "BaseIntermediateOutputPath", 2)]
    [InlineData("-m\u2028 # -p:CustomAfterMicrosoftCommonTargets=x", "CustomAfterMicrosoftCommonTargets", 1)]
    public async Task An_rsp_line_that_sets_a_watched_name_through_a_property_switch_is_a_problem_naming_name_file_and_lineAsync(string text, string name, int line)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.rsp", text), ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the response-file property '{name}' at {At("Directory.Build.rsp", line)} {WatchedTail}"],
            result.Problems);
    }

    [Theory]
    [InlineData("-p:Owner", 1)]
    [InlineData("-p:", 1)]
    [InlineData("/p:=1", 1)]
    [InlineData("-property:Owner;=1", 1)]
    [InlineData("-p:Owner,,Other=1", 1)]
    [InlineData("-p:Owner Other=1", 1)]
    [InlineData("-nologo\n-p:Owner", 2)]
    [InlineData("-nologo -p:Owner", 1)]
    [InlineData("-p:Owner;CustomAfterMicrosoftCommonTargets=x", 1)]
    [InlineData("-p:Owner,CustomAfterMicrosoftCommonTargets=x", 1)]
    [InlineData("-p:CustomAfterMicrosoftCommonProps;Owner=x", 1)]
    [InlineData("-P:Owner,Other=1", 1)]
    [InlineData("-p:Owner:CustomAfterMicrosoftCommonTargets", 1)]
    [InlineData("\t\"@other.rsp", 1)]
    public async Task An_rsp_property_switch_that_will_not_parse_is_a_problem_naming_file_and_lineAsync(string text, int line)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.rsp", text), ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the response-file property at {At("Directory.Build.rsp", line)} {RspWillNotParse}"],
            result.Problems);
    }

    [Theory]
    [InlineData("-nologo\n-p:Owner=me\n")]
    [InlineData("/property:Configuration=Release")]
    [InlineData("-p:Owner=1;Other=2")]
    [InlineData("-p:Owner=-p:Other")]
    [InlineData("-t:Restore -v:minimal")]
    [InlineData("-nologo -pp")]
    [InlineData("-P:Owner=1,Other=2")]
    [InlineData("-p:Configuration=Release")]
    [InlineData("/m")]
    [InlineData("-nologo")]
    [InlineData("-v:m")]
    [InlineData("# -p:CustomAfterMicrosoftCommonTargets=x")]
    [InlineData("   # -rp:BaseIntermediateOutputPath=x")]
    [InlineData("\t#@other.rsp")]
    [InlineData("-nologo\n# -p:BaseIntermediateOutputPath=x\n/m")]
    public async Task An_rsp_line_that_sets_only_unwatched_names_is_no_problemAsync(string text)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.rsp", text), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["a.csproj"], Paths(result));
    }

    [Fact]
    public async Task An_rsp_that_sets_the_property_in_a_watched_name_is_the_mention_and_the_property_problemAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.rsp", "-property:TargetFrameworkVersion=v4.8"), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            [
                "a.csproj: 'Directory.Build.rsp' mentions TargetFramework, so it may set the target frameworks",
                $"a.csproj: the response-file property 'TargetFrameworkVersion' at Directory.Build.rsp:1 {WatchedTail}",
            ],
            result.Problems);
    }

    [Theory]
    [InlineData("-m \"-p:TargetFrameworkIdentifier=x\"", "TargetFrameworkIdentifier")]
    [InlineData("-m \"-p:TargetFrameworkVersion=v4.8\"", "TargetFrameworkVersion")]
    public async Task A_quoted_property_switch_after_another_argument_that_sets_a_watched_name_is_the_mention_and_the_property_problemAsync(string text, string name)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.rsp", text), ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(
            [
                "a.csproj: 'Directory.Build.rsp' mentions TargetFramework, so it may set the target frameworks",
                $"a.csproj: the response-file property '{name}' at Directory.Build.rsp:1 {WatchedTail}",
            ],
            result.Problems);
    }

    [Fact]
    public async Task The_first_offending_line_of_an_rsp_is_the_one_problemAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.rsp", "-nologo\n-p:BaseIntermediateOutputPath=x\n@other.rsp\n-p:Owner"),
            ("a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal([$"a.csproj: the response-file property 'BaseIntermediateOutputPath' at Directory.Build.rsp:2 {WatchedTail}"], result.Problems);
    }

    [Theory]
    [InlineData("\"@other.rsp\"", 1)]
    [InlineData("  \"@other.rsp\"", 1)]
    [InlineData("-nologo\n\"@other.rsp\"\n", 2)]
    [InlineData("\t\"@other.rsp\"", 1)]
    [InlineData("-m @other.rsp", 1)]
    [InlineData("-m \"@other.rsp\"", 1)]
    public async Task A_quoted_include_in_an_rsp_is_a_problem_like_a_bare_oneAsync(string text, int line)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.rsp", text), ("src/a/a.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the response-file include at {At("Directory.Build.rsp", line)} {IncludesNothingRead}"],
            result.Problems);
    }

    // ---- shared files are checked once and every project gets the message (d09s, review 1.4-r15 item 3)

    [Theory]
    [InlineData("Directory.Build.targets", "<Project>\n<PropertyGroup>\n<CustomAfterMicrosoftCommonTargets>x</CustomAfterMicrosoftCommonTargets>\n</PropertyGroup>\n</Project>", "the property 'CustomAfterMicrosoftCommonTargets' at Directory.Build.targets:3 " + WatchedTail)]
    [InlineData("Directory.Build.targets", "<Project>\n<Import Project=\"x.targets\" />\n</Project>", "the Import at Directory.Build.targets:2 names x.targets, " + NamesNoBlob)]
    [InlineData("Directory.Build.targets", "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>", "'Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks")]
    [InlineData("Directory.Build.targets", "<Project><Target></Project>", null)]
    [InlineData("Directory.Build.rsp", "-nologo\n-p:BaseIntermediateOutputPath=x", "the response-file property 'BaseIntermediateOutputPath' at Directory.Build.rsp:2 " + WatchedTail)]
    [InlineData("Directory.Build.rsp", "\"@other.rsp\"", "the response-file include at Directory.Build.rsp:1 " + IncludesNothingRead)]
    [InlineData("Directory.Build.rsp", "-p:Owner", "the response-file property at Directory.Build.rsp:1 " + RspWillNotParse)]
    [InlineData("Directory.Packages.props", "<Project>\n<PropertyGroup>\n<MSBuildProjectExtensionsPath>x</MSBuildProjectExtensionsPath>\n</PropertyGroup>\n</Project>", "the property 'MSBuildProjectExtensionsPath' at Directory.Packages.props:3 " + WatchedTail)]
    public async Task A_shared_file_that_is_refused_is_the_same_refusal_for_every_project_it_reachesAsync(string file, string text, string? fragment)
    {
        string[] projects = ["a/a.csproj", "b/b.csproj", "c/d/c.csproj"];
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            [(file, text), .. projects.Select(project => (project, Tf("net10.0")))]);

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Projects);
        Assert.Equal(projects.Length, result.Problems.Count);
        for (int index = 0; index < projects.Length; index++)
        {
            string prefix = projects[index] + ": ";
            Assert.StartsWith(prefix, result.Problems[index], StringComparison.Ordinal);
            if (fragment is not null)
            {
                Assert.Equal(prefix + fragment, result.Problems[index]);
            }
        }

        _ = Assert.Single(result.Problems.Select(problem => problem[(problem.IndexOf(": ", StringComparison.Ordinal) + 2)..]).Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_clean_shared_file_is_no_problem_for_any_project_it_reachesAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project />"),
            ("Directory.Build.rsp", "-nologo\n-p:Owner=me"),
            ("Directory.Packages.props", "<Project />"),
            ("a/a.csproj", Tf("net10.0")),
            ("b/b.csproj", Tf("net10.0")),
            ("c/c.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Empty(result.Problems);
        Assert.Equal(["a/a.csproj", "b/b.csproj", "c/c.csproj"], Paths(result));
    }

    [Fact]
    public async Task The_obj_files_of_each_project_are_checked_for_that_project_besides_a_shared_fileAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project />"),
            ("a/a.csproj", Tf("net10.0")),
            ("a/obj/a.csproj.g.props", Group("CustomAfterMicrosoftCommonTargets")),
            ("b/b.csproj", Tf("net10.0")),
            ("b/obj/b.csproj.g.props", Group("BaseIntermediateOutputPath")),
            ("c/c.csproj", Tf("net10.0")));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["c/c.csproj"], Paths(result));
        Assert.Equal(
            [
                $"a/a.csproj: the property 'CustomAfterMicrosoftCommonTargets' at a/obj/a.csproj.g.props:3 {WatchedTail}",
                $"b/b.csproj: the property 'BaseIntermediateOutputPath' at b/obj/b.csproj.g.props:3 {WatchedTail}",
            ],
            result.Problems);
    }

    [Fact]
    public async Task The_user_file_of_each_project_is_checked_for_that_project_besides_a_shared_fileAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project />"),
            ("a/a.csproj", Tf("net10.0")),
            ("a/a.csproj.user", Group("ImportDirectoryBuildProps")),
            ("b/b.csproj", Tf("net10.0")),
            ("b/b.csproj.user", "<Project />"));

        HeadProjectsResult result = await ReadAsync(repository);

        Assert.Equal(["b/b.csproj"], Paths(result));
        Assert.Equal([$"a/a.csproj: the property 'ImportDirectoryBuildProps' at a/a.csproj.user:3 {WatchedTail}"], result.Problems);
    }
}
