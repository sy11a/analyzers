using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The evaluated-files walk of one project (issue #971): the mention an evaluated file carries — a file MSBuild evaluates around
/// a project mentions the target framework property only where the text may decide it, an element the reader collects as
/// evaluated or a stray outside a <c>Target</c> or a <c>UsingTask</c> subtree, and the same names inside one, in a task's
/// attributes, in an inline task's innocent code or in a comment decide nothing — and the one text inside a <c>Target</c> the
/// allowlist contract judges (issue #993, ruling 2026-10-30): a crossing task is ANY element inside a <c>Target</c> that
/// carries a <c>Projects</c> attribute, clean only if all arms hold, else the one refusal naming the task, the file and the
/// line. R-a: the <c>Projects</c> list is a <c>;</c> list whose every entry is a tracked literal, or one <c>$(Name)</c> whose
/// LAST definition in MSBuild's evaluation order across the FLATTENED set — the carrying document, the props chain, every
/// evaluated file, the project's own file — is one unconditioned top-level literal (an earlier conditioned definition a later
/// plain one overrides is dead; a conditioned definition after the last plain one is the winner and refuses; a definition
/// under ANY <c>Target</c>, a task <c>Output</c>'s <c>PropertyName</c> included, refuses; a name a response-file switch sets
/// refuses; a name the set defines nowhere refuses — the fail-closed default), its value splitting on <c>;</c> once, a nested
/// reference refusing and the <c>$(MSBuildThisFileDirectory)</c> token anchoring a piece to the DEFINING file — while a raw
/// entry's bare relative value resolves against the project the walk is on and an anchored one keeps the writing file's own
/// directory; no <c>@(</c> or <c>%(</c> anywhere in <c>Projects</c>. R-b: no <c>TargetAndPropertyListSeparators</c>, no
/// parameter claimed under two spellings, no <c>%XX</c> escape in any list. R-c: every name of the four lists sits on its
/// parameter kind's allowlist — the pair lists <c>Properties</c>/<c>AdditionalProperties</c> the strict
/// <c>{Configuration, Platform}</c>, the name lists <c>RemoveProperties</c>/<c>GlobalPropertiesToRemove</c> the same beside
/// MSBuild's seven solution-build globals (ruling 2) — the two framework spellings going to the equal-moniker arm instead: the
/// written moniker must equal the target's own declaration. R-d: the five metadata names on ANY item naming outside the
/// allowlist refuse. R-f: an in-<c>Target</c> <c>Exec</c> whose command names a build or carries an expansion token —
/// <c>$(</c>, <c>@(</c>, <c>%(</c> — refuses, and a <c>UsingTask</c> with a
/// <c>TaskFactory</c> whose body names an escape token refuses — every other inline task the stated boundary of a static
/// reader. A tree that carries a solution-level build file refuses whole. The literal import the walk follows: an
/// <c>Import</c> of a tracked file of the tree, named exactly, is not refused for the import; the file it names joins the walk
/// and is checked the same way, recursively, and one file is checked once however many imports reach it. Every other spelling
/// — a property, a property function, a wildcard, a rooted path, an <c>Sdk</c> attribute, a condition that names the framework
/// or a watched property, and the spellings Windows normalizes away (<c>\</c> or <c>:</c> anywhere, a name ending in <c>.</c> or
/// a space) — is refused as the import the gate does not read, and a literal import that names no tracked file is
/// refused as naming one the repository does not carry. A response file, whose lines are not XML, is judged on its whole text,
/// and a file that will not parse keeps its own refusal. Real git repositories in temp directories.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class EvaluatedFilesWalkTests
{
    private const string NamesNoBlob = "which is not a blob in the repository";

    private const string WatchedTail = "may set the target frameworks or change the files MSBuild imports";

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

    private static string Targets(string import) => Lines("<Project>", import, "</Project>");

    // One task call inside a `Target`, on line 3: the only place a task
    // call runs, and the only place the cross-project write is collected.
    private static string InTarget(string task) => Lines("<Project>", "<Target Name=\"T\">", task, "</Target>", "</Project>");

    // The write names the moniker literally: a `Properties` list that
    // carries an expansion token is one the gate cannot read (review r40,
    // M1), for MSBuild expands it before the task parses the list, and
    // such a write is collected with no moniker the equality could ever
    // clear. The unreadable shape has its own rows below.
    private static string Write(string projects, string moniker)
        => $"<MSBuild Projects=\"{projects}\" Targets=\"GetTargetPath\" Properties=\"Configuration=Debug;TargetFramework={moniker}\" />";

    private static string Declaration(string frameworks = "net8.0")
        => Lines("<Project>", "<PropertyGroup>", $"<TargetFramework>{frameworks}</TargetFramework>", "</PropertyGroup>", "</Project>");

    // A props file that defines one name: the chain a write's `$(Name)`
    // entry resolves against (review r41, §2), and the group it defines
    // it in carries a `Condition` when one is given.
    private static string Props(string name, string value, string? condition = null)
    {
        return Lines(
            "<Project>",
            condition is null ? "<PropertyGroup>" : $"<PropertyGroup Condition=\"{condition}\">",
            $"<{name}>{value}</{name}>",
            "</PropertyGroup>",
            "</Project>");
    }

    /// <summary>
    /// The files of one head, committed in a temporary repository, read as one project of the head.
    /// </summary>
    private static async Task<HeadProjectsResult> ReadAsync(params (string Path, string Text)[] files)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            files.ToDictionary(f => f.Path, f => f.Text, StringComparer.Ordinal),
            Token);
        HeadCommitResult read = await HeadCommit.ReadAsync(repository.WorkDirectory, "HEAD", Token);
        HeadCommit head = read.Head ?? throw new InvalidOperationException(read.Problem);
        return await HeadProjects.ReadAsync(head, [], Token);
    }

    private static string[] Paths(HeadProjectsResult result) => [.. result.Projects.Select(p => p.Path)];

    // ---- the mention: the text that decides nothing

    [Fact]
    public async Task A_task_inside_a_Target_that_writes_the_framework_across_a_Projects_attribute_refusesAsync()
    {
        string targets = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"p.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=$(Configuration);TargetFramework=netstandard2.0\" />",
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 may set another project's target frameworks"],
            result.Problems);
    }

    // R-c: every name the four lists carry sits on its parameter kind's
    // allowlist — the pair lists the strict `{Configuration, Platform}`,
    // the name lists the same beside the solution-build globals — and
    // any other name refuses the write whatever the entry resolves to.
    [Theory]
    [InlineData("Properties=\"Owner=ops\"")]
    [InlineData("AdditionalProperties=\"Stage=prod\"")]
    [InlineData("RemoveProperties=\"Unwatched\"")]
    public async Task A_task_whose_property_lists_name_a_non_allowlisted_name_refusesAsync(string attributes)
    {
        string targets = InTarget($"<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" {attributes} />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // R-c: the strict pair allowlist — `Configuration` and `Platform`
    // name nothing the contract refuses, so a write carrying only them
    // names no framework, asks no moniker and stays clean.
    [Fact]
    public async Task A_write_whose_Properties_carry_only_allowlisted_names_is_cleanAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Debug;Platform=AnyCPU\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
    }

    // R-c (ruling 2): the name lists may also strip MSBuild's seven
    // solution-build globals — each removal moves the child build
    // closer to what the static reader sees — so a write removing all
    // of them stays clean.
    [Theory]
    [InlineData("RemoveProperties")]
    public async Task A_name_list_stripping_the_solution_globals_is_cleanAsync(string attribute)
    {
        string targets = InTarget($"<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" {attribute}=\"BuildingSolutionFile;CurrentSolutionConfigurationContents;SolutionDir;SolutionPath;SolutionName;SolutionFileName;SolutionExt\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
    }

    // R-c (ruling 2): the solution globals sit on the NAME lists'
    // allowlist only — the pair lists keep the strict
    // `{Configuration, Platform}` — so the same names in `Properties`
    // still refuse.
    [Theory]
    [InlineData("SolutionDir")]
    [InlineData("BuildingSolutionFile")]
    public async Task A_solution_global_in_Properties_still_refusesAsync(string name)
    {
        string targets = InTarget($"<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"{name}=x\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // The list the gate cannot read may name the framework just the same:
    // MSBuild expands the token before the task parses the list, so the
    // write is collected with no moniker the equality could ever clear and
    // refuses (review r40, M1) — even where the literal text names no
    // framework at all.
    //
    // The write's `Projects` entry is TRACKED and its value's expansion
    // carries the framework pair: a top-level `X` of
    // `Release;TargetFramework=net45` makes MSBuild write
    // `TargetFramework=net45` the raw text never spells (review 1059, A).
    // The entry is clean and the raw names are allowlisted, so the
    // expansion alone decides.
    [Theory]
    [InlineData("Properties=\"Configuration=$(X)\"")]
    [InlineData("AdditionalProperties=\"Configuration=$(X)\"")]
    [InlineData("RemoveProperties=\"$(X)\"")]
    [InlineData("Properties=\"Configuration=@(X)\"")]
    [InlineData("Properties=\"Configuration=%(X)\"")]
    public async Task A_task_whose_property_list_carries_an_expansion_token_refusesAsync(string attributes)
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<X>Release;TargetFramework=net45</X>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            $"<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" {attributes} />",
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:6 {CrossWriteTail}"],
            result.Problems);
    }

    // The same expansion in an R-d metadata VALUE: the item's
    // `Properties` / `AdditionalProperties` names are allowlisted and its
    // value carries a token, so the value refuses beside its names.
    [Theory]
    [InlineData("Properties")]
    [InlineData("AdditionalProperties")]
    public async Task Item_metadata_whose_value_carries_an_expansion_token_refusesAsync(string metadata)
    {
        string targets = Lines(
            "<Project>",
            "<ItemGroup>",
            $"<P Include=\"p.proj\" {metadata}=\"Configuration=$(X)\" />",
            "</ItemGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the '{metadata}' item metadata at Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // B: the PIECE an admitted `$(Victim)` expansion contributes passes
    // the `%XX` escape scan the raw text passes (review 1059, B) —
    // MSBuild unescapes an item spec, so `b%41.csproj` names `bA.csproj`.
    // Once with the escaped literal tracked and declaring the written
    // moniker (the equal-moniker arm would clear it), once with the
    // unescaped twin tracked and diverging: the escape alone refuses.
    [Theory]
    [InlineData("net8.0")]
    [InlineData("net10.0")]
    public async Task A_piece_carrying_a_percent_escape_refusesAsync(string twinFramework)
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<Victim>../b/b%41.csproj</Victim>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            Write("$(Victim)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b%41.csproj", Tf("net8.0")),
            ("src/b/bA.csproj", Tf(twinFramework)));

        Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
        Assert.Contains(
            $"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:6 {CrossWriteTail}",
            result.Problems,
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_PropertyGroup_inside_a_Target_is_no_mentionAsync()
    {
        string targets = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<PropertyGroup>",
            "<TargetFramework>net8.0</TargetFramework>",
            "</PropertyGroup>",
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task The_code_of_an_inline_task_is_no_mentionAsync()
    {
        string targets = Lines(
            "<Project>",
            "<UsingTask TaskName=\"T\" TaskFactory=\"RoslynCodeTaskFactory\" AssemblyFile=\"$(MSBuildBinPath)/x.dll\">",
            "<Task>",
            "<Code><![CDATA[string text = \"nothing\";]]></Code>",
            "</Task>",
            "</UsingTask>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task The_framework_in_a_comment_is_no_mentionAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", "<Project>\n<!-- TargetFramework -->\n</Project>\n"),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    // ---- the mention: the text that decides

    [Fact]
    public async Task An_evaluated_declaration_is_a_mentionAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", "<Project>\n<PropertyGroup>\n<TargetFramework>net8.0</TargetFramework>\n</PropertyGroup>\n</Project>\n"),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    [Theory]
    [InlineData("<Project>\n<ItemGroup>\n<Compile Include=\"a.cs\">\n<TargetFrameworks>net8.0</TargetFrameworks>\n</Compile>\n</ItemGroup>\n</Project>\n")]
    [InlineData("<Project>\n<ProjectExtensions>\n<TargetFramework>net8.0</TargetFramework>\n</ProjectExtensions>\n</Project>\n")]
    public async Task A_stray_outside_a_Target_is_a_mentionAsync(string targets)
    {
        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    // ---- the cross-project write (issue #993)

    private const string CrossWriteTail = "may set another project's target frameworks";

    // The maintainer's ruling: a crossing write refuses unless the moniker it
    // writes EQUALS the target project's own declared moniker — an equal write is
    // a no-op the build materializes into what the gate already reports.
    [Fact]
    public async Task A_write_whose_moniker_equals_the_target_projects_own_declaration_is_cleanAsync()
    {
        // The entry names the target the way MSBuild names one: the
        // item spec is resolved against the project the build is on —
        // `src/a` here — so the entry is the one that reaches
        // `src/b/b.csproj` from there.
        string targets = InTarget(Write("../b/b.csproj", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_write_whose_moniker_diverges_from_the_target_projects_own_declaration_refusesAsync()
    {
        // The entry resolves against the project the build is on —
        // `src/a` here — so it names `src/b/b.csproj` from there, and
        // the written moniker diverges from that project's own.
        string targets = InTarget(Write("../b/b.csproj", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
            ],
            result.Problems);
    }

    [Fact]
    public async Task A_target_that_declares_several_frameworks_exempts_a_write_naming_any_one_of_themAsync()
    {
        // The entry resolves against the project the build is on —
        // `src/a` here — so it names `src/b/b.csproj` from there.
        string targets = InTarget(Write("../b/b.csproj", "net9.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0;net9.0", "TargetFrameworks")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
    }

    // ---- the cross-project write: the target a `$(Name)` entry names (issue #993)

    [Fact]
    public async Task A_Projects_reference_the_document_defines_at_the_top_level_is_resolved_and_judgedAsync()
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject>$(MSBuildThisFileDirectory)src/b/b.csproj</OtherProject>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult equal = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));
        HeadProjectsResult diverging = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net10.0")));

        Assert.Empty(equal.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(equal));
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:6 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:6 {CrossWriteTail}",
            ],
            diverging.Problems);
    }

    // MSBuild evaluates an in-target group at execution time — the pass the
    // write's own task runs in — so the entry may expand to that
    // definition's value wherever it sits, and the gate refuses rather than
    // guess which value the build sees (review r40, M2).
    [Fact]
    public async Task A_Projects_reference_the_document_defines_only_under_the_Target_refusesAsync()
    {
        string targets = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<PropertyGroup>",
            "<OtherProject>src/b/b.csproj</OtherProject>",
            "</PropertyGroup>",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:6 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:6 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // The fail-closed default (ruling 2026-10-30): a name the
    // flattened set defines nowhere refuses — the earlier rounds'
    // inert bucket is gone, for the name may expand to anything once
    // the files around the project change.
    [Fact]
    public async Task A_Projects_reference_the_document_never_defines_refusesAsync()
    {
        string targets = InTarget(Write("$(_MissingProject)", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal([$"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}"], result.Problems);
    }

    // The name the document defines at the top level AND under the
    // `Target`: the in-target definition is the one the build sees at the
    // pass the write's own task runs in, so the gate refuses rather than
    // guess (review r40, M2).
    [Fact]
    public async Task A_Projects_reference_the_document_defines_at_the_top_level_and_under_the_Target_refusesAsync()
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject>src/b/b.csproj</OtherProject>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            "<PropertyGroup>",
            "<OtherProject>src/c/c.csproj</OtherProject>",
            "</PropertyGroup>",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:9 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:9 {CrossWriteTail}",
                $"src/c/c.csproj: the MSBuild task at Directory.Build.targets:9 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // The fail-closed default answers the reserved-looking names too:
    // `MSBuild`'s own properties are set in every evaluation and the
    // environment's ride MSBuild's property table unseen, so the set
    // defines none of them and the entry refuses (review r40, M2; the
    // reserved-name lists of the earlier rounds are gone).
    [Theory]
    [InlineData("$(MSBuildProjectFullPath)")]
    [InlineData("$(msbuildprojectdirectory)")]
    [InlineData("$(PATH)")]
    [InlineData("$(path)")]
    public async Task A_Projects_reference_of_a_reserved_name_refusesAsync(string entry)
    {
        string targets = InTarget(Write(entry, "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal([$"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}"], result.Problems);
    }

    [Fact]
    public async Task A_conditioned_definition_of_a_Projects_reference_selects_between_targets_and_refusesAsync()
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject Condition=\"'$(Configuration)' == 'Debug'\">src/b/b.csproj</OtherProject>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:6 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:6 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // ---- the cross-project write: the shapes that refuse or stay inert (issue #993)

    [Fact]
    public async Task A_RemoveProperties_that_names_the_framework_is_a_clean_removalAsync()
    {
        // The entry names the walked project itself, resolved against
        // the project the build is on — `src/a` here. The removal
        // strips the inner build's global framework (review 1059, F).
        string targets = InTarget("<MSBuild Projects=\"a.csproj\" Targets=\"GetTargetPath\" RemoveProperties=\"TargetFramework\" />");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    // The crossing task is ANY element inside a `Target` that carries a
    // `Projects` attribute — a fully qualified task name included: the
    // contract judges the write whatever the element is called, and the
    // refusal names the task as written.
    [Fact]
    public async Task A_fully_qualified_task_name_is_collected_and_refusesAsync()
    {
        // The entry resolves against the project the build is on —
        // `src/a` here — so it names `src/b/b.csproj` from there, and
        // the written moniker diverges from that project's own.
        string targets = InTarget("<Microsoft.Build.Tasks.MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net9.0\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the Microsoft.Build.Tasks.MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // R-b: a `%XX` escape anywhere in the raw lists names what the raw
    // text does not — MSBuild unescapes it before the task parses the
    // list — so the shape refuses. The write sits in `src/a`'s own
    // targets, so it is `src/a` the walk refuses; the project beside it
    // stays.
    [Fact]
    public async Task An_escape_in_a_property_list_refusesAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"Target%46ramework=esc2\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // R-b: a `TargetAndPropertyListSeparators` attribute has the task
    // parse the lists on separators the gate does not read, so the
    // shape refuses whatever the lists say; the project beside the
    // walked one stays.
    [Fact]
    public async Task A_TargetAndPropertyListSeparators_attribute_refusesAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" TargetAndPropertyListSeparators=\"|\" Properties=\"X=1|TargetFramework=sep3\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // R-c: any global property can change the child's moniker — a child
    // whose TargetFramework reads `$(MyTfm)` builds whatever `MyTfm`
    // the write passes — so a non-allowlisted name refuses whatever the
    // target declares.
    [Fact]
    public async Task A_non_allowlisted_name_in_Properties_refusesAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"MyTfm=net45\" />");
        string child = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<MyTfm>net8.0</MyTfm>",
            "<TargetFramework>$(MyTfm)</TargetFramework>",
            "</PropertyGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", child));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // R-a: no `@(` or `%(` anywhere in `Projects` — the item and
    // metadata expansions MSBuild runs before the task binds the list.
    [Theory]
    [InlineData("@(ProjectReferences)")]
    [InlineData("@(P).csproj")]
    [InlineData("%(P).csproj")]
    [InlineData("src/*.csproj")]
    public async Task A_Projects_list_the_gate_cannot_read_names_no_target_to_ask_and_refusesAsync(string projects)
    {
        string targets = InTarget($"<MSBuild Projects=\"{projects}\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net8.0\" />");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal([$"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}"], result.Problems);
    }

    // R-a (ruling 2): the list may be a `;` list of literals — every
    // entry resolving to a tracked project that declares the written
    // moniker — and the whole write stays clean.
    [Fact]
    public async Task A_semicolon_list_of_tracked_literals_is_cleanAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj;../c/c.csproj\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net8.0\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj", "src/c/c.csproj"], Paths(result));
    }

    // R-a (ruling 2): any entry failing — one that names no tracked
    // project of the tree — refuses the whole write, the tracked entry
    // beside it notwithstanding.
    [Fact]
    public async Task A_list_with_one_untracked_entry_refusesAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj;../missing/missing.csproj\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net8.0\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // R-a: a name a `-p:` switch of the response file sets is a GLOBAL
    // property — it rides MSBuild's property table above every file the
    // tree carries — so the contract refuses a `$(Name)` entry it sets,
    // whatever the set defines beside it.
    [Fact]
    public async Task A_name_a_response_file_switch_sets_refusesAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.props", Props("OtherProject", "../b/b.csproj")),
            ("Directory.Build.targets", targets),
            ("Directory.Build.rsp", "-p:OtherProject=../x/x.csproj\n"),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // R-a: the set is every evaluated file — a name defined only in the
    // nearest `Directory.Packages.props`, an evaluated file on the props
    // side, is the set's one literal, and the write is judged by it like
    // by any other definition.
    [Fact]
    public async Task A_name_another_evaluated_file_defines_resolvesAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("Directory.Packages.props", Props("OtherProject", "../b/b.csproj")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
    }

    // The anchored expanded value: a top-level definition the
    // `$(MSBuildThisFileDirectory)` token anchors contributes its piece,
    // but a nested `$(` after the leading token is text the gate does
    // not expand — the value is no literal, and the entry refuses.
    [Fact]
    public async Task A_nested_reference_after_the_leading_token_refusesAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.props", Props("OtherProject", "$(MSBuildThisFileDirectory)src/$(Base)/b.csproj")),
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // Ruling 3: an earlier conditioned definition a later plain one
    // overrides is dead — the plain one is the last definition, its
    // value the one the build sees, and an equal moniker exempts the
    // write.
    [Fact]
    public async Task An_earlier_conditioned_definition_a_later_plain_one_overrides_is_cleanAsync()
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject Condition=\"'$(Configuration)' == 'Debug'\">../c/c.csproj</OtherProject>",
            "<OtherProject>../b/b.csproj</OtherProject>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj", "src/c/c.csproj"], Paths(result));
    }

    // Ruling 3: a conditioned definition after the last plain one IS
    // the winner — its value is unknown to a static reader — and the
    // write refuses with it.
    [Fact]
    public async Task A_conditioned_definition_after_the_last_plain_one_refusesAsync()
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject>../b/b.csproj</OtherProject>",
            "<OtherProject Condition=\"'$(Configuration)' == 'Debug'\">../c/c.csproj</OtherProject>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:7 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:7 {CrossWriteTail}",
                $"src/c/c.csproj: the MSBuild task at Directory.Build.targets:7 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // Ruling 3, condition 1 (the real order): the `.targets` side is
    // LAST — a conditioned redefinition there stands after the project
    // body's plain one, is the winner, and refuses.
    [Fact]
    public async Task A_conditioned_redefinition_in_the_targets_side_after_the_projects_plain_one_refusesAsync()
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject Condition=\"'$(Configuration)' == 'Debug'\">../c/c.csproj</OtherProject>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");
        string project = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject>../b/b.csproj</OtherProject>",
            "<TargetFramework>net10.0</TargetFramework>",
            "</PropertyGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", project),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:6 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:6 {CrossWriteTail}",
                $"src/c/c.csproj: the MSBuild task at Directory.Build.targets:6 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // Ruling 3, condition 2: a task `Output`'s `PropertyName` names a
    // property the task writes at execution time — the same in-target
    // set a `PropertyGroup` under the `Target` defines into — so a name
    // it carries refuses a `$(Name)` entry whatever the task.
    [Fact]
    public async Task A_task_Output_PropertyName_defining_the_name_refusesAsync()
    {
        string targets = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"$(OtherProject)\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net8.0\">",
            "<Output TaskParameter=\"TargetOutputs\" PropertyName=\"OtherProject\" />",
            "</MSBuild>",
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    [Fact]
    public async Task A_task_that_names_no_other_project_stays_no_mention_however_its_Properties_readAsync()
    {
        string targets = InTarget("<MSBuild Targets=\"GetTargetPath\" Properties=\"Configuration=$(Configuration);TargetFramework=net8.0\" />");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    // ---- the cross-project write: the shapes review r40 closed (issue #993)

    // The write whose list the gate cannot read literally: MSBuild expands
    // the token before the task parses the list, so the write executes
    // whatever the literal text names, and the gate collects it with no
    // moniker the equality could ever clear (review r40, M1).
    [Theory]
    [InlineData("Properties=\"$(P)\"")]
    [InlineData("Properties=\"@(P)\"")]
    [InlineData("Properties=\"%(P)\"")]
    [InlineData("RemoveProperties=\"$(P)\"")]
    public async Task A_write_whose_list_the_gate_cannot_read_refusesAsync(string attributes)
    {
        // The entry resolves against the project the build is on —
        // `src/a` here — so it names `src/b/b.csproj` from there.
        string targets = InTarget($"<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" {attributes} />");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // The indirect write: the framework named, its value expanded — the
    // gate cannot read the moniker, for MSBuild expands the value before
    // the task parses the list (review r40, M1).
    [Fact]
    public async Task A_write_that_names_the_framework_indirectly_refusesAsync()
    {
        // The entry resolves against the project the build is on —
        // `src/a` here — so it names `src/b/b.csproj` from there.
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=$(T)\" />");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // The two task names the write is collected from are matched the way
    // MSBuild's task registry matches them: ignoring case (review r40, M3).
    [Fact]
    public async Task A_MsBuild_task_whose_name_differs_in_case_is_collected_and_refusesAsync()
    {
        // The entry resolves against the project the build is on —
        // `src/a` here — so it names `src/b/b.csproj` from there, and
        // the written moniker diverges from that project's own: the
        // refusal is the collection's own.
        string targets = InTarget("<MsBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net9.0\" />");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MsBuild task at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/b/b.csproj: the MsBuild task at Directory.Build.targets:3 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // The task's name is kept as written whatever its case — the
    // refusal names the element the file spells (the contract matches
    // no name; any element carrying a `Projects` attribute is the
    // write).
    [Fact]
    public async Task A_lowercase_task_name_is_collected_and_refusesAsync()
    {
        // The entry resolves against the project the build is on —
        // `src/a` here — so it names `src/b/b.csproj` from there, and
        // the written moniker diverges from that project's own: the
        // refusal is the collection's own.
        string targets = InTarget("<msbuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net9.0\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the msbuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // A namespace declaration is no task parameter: the build never sees
    // it, so the real attribute beside it is the one the gate reads (review
    // r40, M4).
    [Fact]
    public async Task A_namespace_declaration_is_no_task_parameter_and_the_real_file_is_judgedAsync()
    {
        // The real file is named the way MSBuild names one: the item
        // spec resolves against the project the build is on — `src/a`
        // here — so the entry reaches `src/b/b.csproj` from there.
        string targets = InTarget("<MSBuild xmlns:Projects=\"http://example.com/c.csproj\" Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net8.0\" />");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
    }

    // A parameter the element claims under two spellings is a claim whose
    // binding MSBuild does not establish, so the write refuses (review
    // r40, M4).
    [Fact]
    public async Task A_parameter_claimed_twice_refusesAsync()
    {
        // The entries resolve against the project the build is on —
        // `src/a` here — so they name `src/b/b.csproj` and
        // `src/c/c.csproj` from there.
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" PROJECTS=\"../c/c.csproj\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net8.0\" />");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // ---- the cross-project write: the arms of the exemption review r40 left uncovered (issue #993)

    // The target rest anchored at the exact `$(MSBuildThisFileDirectory)`
    // token with a `/` right after it: the token itself ends in the
    // separator, so the value names the same directory the write's file
    // sits in, and the target is judged.
    [Fact]
    public async Task A_target_rest_anchored_at_the_token_with_a_slash_names_the_targetAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"$(MSBuildThisFileDirectory)/src/b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net8.0\" />");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
    }

    // The target the entry names is a tracked file of the tree that is no
    // project: it declares no moniker, so the equality has nothing to
    // clear and the write refuses.
    [Fact]
    public async Task A_target_that_is_no_project_refusesAsync()
    {
        // The entry resolves against the project the build is on —
        // `src/a` here — so it names the readme at the root.
        string targets = InTarget("<MSBuild Projects=\"../README.md\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net8.0\" />");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("README.md", "# the readme\n"),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal([$"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}"], result.Problems);
    }

    // The target's own declaration is refused: the equality is unknown and
    // the write refuses with it (fail closed).
    [Fact]
    public async Task A_target_whose_declaration_could_not_be_read_refusesAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"b.csproj\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net8.0\" />");

        string target = Lines(
            "<Project Sdk=\"Microsoft.NET.Sdk\">",
            "<PropertyGroup>",
            "<TargetFramework>net8.0</TargetFramework>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            "<PropertyGroup>",
            "<TargetFramework>net9.0</TargetFramework>",
            "</PropertyGroup>",
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/b/Directory.Build.targets", targets),
            ("src/b/b.csproj", target));

        Assert.Empty(result.Projects);
        Assert.Equal([$"src/b/b.csproj: the MSBuild task at src/b/Directory.Build.targets:3 {CrossWriteTail}"], result.Problems);
    }

    // The list names two targets: the first one declares the written
    // moniker, the second one does not, and the write refuses for the
    // whole list.
    [Fact]
    public async Task A_Projects_list_with_one_equal_and_one_diverging_entry_refusesAsync()
    {
        // The entries resolve against the project the build is on —
        // `src/a` here — so they name `src/b/b.csproj` and
        // `src/c/c.csproj` from there: the first declares the written
        // moniker, the second does not.
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj;../c/c.csproj\" Targets=\"GetTargetPath\" Properties=\"TargetFramework=net8.0\" />");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/c/c.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // ---- the cross-project write: the chain the name resolves against (review r41, §2; review r42, M1 and M2)

    // The name a `$(Name)` entry resolves against is looked up in the
    // carrying document AND in the props chain of the project the write
    // is judged for (review r41, §2): MSBuild's property table is
    // global to the evaluation, so a name the nearest
    // `Directory.Build.props` defines is set in the build whether the
    // file the write sits in says it or not — and the chain's value is
    // judged like any other: an equal moniker exempts the write, a
    // diverging one refuses it.
    [Fact]
    public async Task A_Projects_reference_the_props_chain_defines_is_resolved_and_judgedAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net8.0"));

        HeadProjectsResult equal = await ReadAsync(
            ("src/a/Directory.Build.props", Props("OtherProject", "../b/b.csproj")),
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));
        HeadProjectsResult diverging = await ReadAsync(
            ("src/a/Directory.Build.props", Props("OtherProject", "../b/b.csproj")),
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net10.0")));

        Assert.Empty(equal.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(equal));
        Assert.Equal(["src/b/b.csproj"], Paths(diverging));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            diverging.Problems);
    }

    // The fail-closed default: the flattened set — the carrying
    // document, the chain, every evaluated file — answers no
    // definition, and the entry refuses (the inert bucket of the
    // earlier rounds is gone).
    [Fact]
    public async Task A_Projects_reference_neither_the_document_nor_the_chain_defines_refusesAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.props", Props("Other", "../b/b.csproj")),
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // Ruling 3: the LAST definition in MSBuild's evaluation order wins
    // — the `.targets` side LAST — so the carrying targets' plain
    // definition overrides the props chain's: its value is the one the
    // build sees, and an equal moniker exempts the write. The
    // two-definitions refusal of the earlier rounds is gone.
    [Fact]
    public async Task A_Projects_reference_the_targets_side_defines_last_winsAsync()
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject>../b/b.csproj</OtherProject>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.props", Props("OtherProject", "../c/c.csproj")),
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj", "src/c/c.csproj"], Paths(result));
    }

    // A conditioned definition in the chain selects between targets and
    // refuses: the gate does not guess which side applies.
    [Fact]
    public async Task A_conditioned_definition_in_the_props_chain_selects_between_targets_and_refusesAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.props", Props("OtherProject", "../b/b.csproj", "'$(Configuration)' == 'Debug'")),
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // A definition under a `Target` in the chain refuses: MSBuild
    // evaluates an in-target group at execution time — the pass the
    // write's own task runs in — and the entry may expand to that
    // definition's value wherever it sits.
    [Fact]
    public async Task A_definition_under_the_Target_in_the_props_chain_refusesAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net8.0"));
        string props = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<PropertyGroup>",
            "<OtherProject>../b/b.csproj</OtherProject>",
            "</PropertyGroup>",
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.props", props),
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // A write in a shared `Directory.Build.targets` is judged against
    // the chain of the project the walk is on (review r42, M1): the
    // file's own text is one thing every project reads, the chain is
    // each project's own — the project whose chain names an equal
    // moniker stays clean, the one whose chain diverges refuses, and
    // the projects whose set defines the name nowhere refuse with it
    // (the fail-closed default).
    [Fact]
    public async Task A_write_in_a_shared_targets_is_judged_against_the_walked_projects_chainAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/Directory.Build.props", Props("OtherProject", "../b/b.csproj")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/Directory.Build.props", Props("OtherProject", "../d/d.csproj")),
            ("src/c/c.csproj", Tf("net10.0")),
            ("src/d/d.csproj", Tf("net10.0")));

        Assert.Equal(["src/a/a.csproj"], Paths(result));
        Assert.Equal(
            [
                $"src/b/b.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/c/c.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/d/d.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // A chain definition's bare relative value resolves against the
    // CURRENT project (review r42, M2): MSBuild resolves the `Projects`
    // item against the project the build is on, not against the file the
    // definition sits in. The two bases differ here — the props file
    // stands at the root, the project under `src/a` — so the value
    // names `src/x/b.csproj` and no other.
    [Fact]
    public async Task A_bare_relative_definition_resolves_against_the_current_projectAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.props", Props("OtherProject", "../x/b.csproj")),
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/x/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/x/b.csproj"], Paths(result));
    }

    // A value the `$(MSBuildThisFileDirectory)` token anchors keeps the
    // directory of the file the definition sits in (review r42, M2) —
    // the token's own literal semantics. The two bases differ here too:
    // the props file stands at the root and the project under `src/a`.
    [Fact]
    public async Task An_anchored_definition_keeps_the_defining_files_baseAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.props", Props("OtherProject", "$(MSBuildThisFileDirectory)src/x/b.csproj")),
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/x/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/x/b.csproj"], Paths(result));
    }

    // Review r45, m1: the `.targets` side is NEAREST-ONLY — MSBuild
    // imports the nearest ancestor's `Directory.Build.targets` alone, so
    // a farther ancestor's clean plain literal is no part of the
    // evaluation and does not rank. The nearer conditioned definition is
    // the set's winner, its value unknown to a static reader, and the
    // write refuses where the each-ancestor ranking of the earlier
    // rounds read the farther literal and stayed clean.
    [Fact]
    public async Task The_farther_ancestors_plain_definition_no_longer_ranks_beside_the_nearer_conditioned_oneAsync()
    {
        string farther = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject>../b/b.csproj</OtherProject>",
            "</PropertyGroup>",
            "</Project>");
        string nearer = Lines(
            "<Project>",
            "<PropertyGroup Condition=\"'$(Configuration)' == 'Debug'\">",
            "<OtherProject>../b/b.csproj</OtherProject>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", farther),
            ("src/a/Directory.Build.targets", nearer),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:6 {CrossWriteTail}"],
            result.Problems);
    }

    // R-c judges four lists — `Properties`, `AdditionalProperties`,
    // `RemoveProperties`, `GlobalPropertiesToRemove` — and no others:
    // `UndefineProperties` is no list the contract reads, so a write
    // carrying it is judged without it whatever the list names (the
    // unbound-list refusal of review r42 is gone with the allowlist).
    [Theory]
    [InlineData("UndefineProperties=\"TargetFramework\"")]
    [InlineData("UndefineProperties=\"Other\"")]
    [InlineData("UndefineProperties=\"$(P)\"")]
    public async Task A_write_carrying_UndefineProperties_is_judged_without_itAsync(string attributes)
    {
        string targets = InTarget($"<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" {attributes} />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
    }

    // R-c: the pair lists keep the strict allowlist — an
    // `AdditionalProperties` whose every name is `Configuration` or
    // `Platform` names no framework and no forbidden name, and the
    // write is judged by its entries alone.
    [Fact]
    public async Task A_write_whose_AdditionalProperties_carries_only_allowlisted_names_is_cleanAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" AdditionalProperties=\"Configuration=Debug;Platform=AnyCPU\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
    }

    // R-c: an `AdditionalProperties` framework pair is one the
    // equal-moniker arm cannot read — the machinery reads the written
    // moniker off `Properties` alone — and a name outside the allowlist
    // refuses whatever the entry resolves to: either list refuses the
    // write.
    [Theory]
    [InlineData("AdditionalProperties=\"TargetFramework=net8.0\"")]
    [InlineData("AdditionalProperties=\"$(P)\"")]
    public async Task A_write_whose_AdditionalProperties_names_outside_the_allowlist_refusesAsync(string attributes)
    {
        string targets = InTarget($"<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" {attributes} />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // ---- the cross-project write: the sides the set ranks (review r45, m3)

    // The project's `.user` file is a side the ranking does not place
    // (`Unranked`): ranking it first or last could both hide a later
    // real definition behind an earlier one, so ANY definition of the
    // looked-up name it carries refuses the write, plain or conditioned,
    // whatever the rest of the set defines.
    [Theory]
    [InlineData(null)]
    [InlineData("'$(Configuration)' == 'Debug'")]
    public async Task A_definition_in_the_user_file_is_an_unranked_side_and_refusesAsync(string? condition)
    {
        string targets = InTarget(Write("$(OtherProject)", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj.user", Props("OtherProject", "../b/b.csproj", condition)),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // The project's own `obj` extension props rank on the PROPS side —
    // the import `Microsoft.Common.props` makes after the chain and
    // before the body — so the body's plain definition overrides the
    // extension file's and the write names the project the body
    // declares. Ranked on the targets side instead, the extension
    // file's value would be the last one standing and the write would
    // refuse.
    [Fact]
    public async Task The_extension_props_ranks_on_the_props_side_and_the_project_body_overrides_itAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net10.0"));
        string project = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject>../c/c.csproj</OtherProject>",
            "<TargetFramework>net10.0</TargetFramework>",
            "</PropertyGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/obj/a.csproj.g.props", Props("OtherProject", "../b/b.csproj")),
            ("src/a/a.csproj", project),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj", "src/c/c.csproj"], Paths(result));
    }

    // The project's own `obj` extension targets rank on the TARGETS
    // side, BEFORE the nearest `Directory.Build.targets` — MSBuild
    // imports the nearest targets LAST (Microsoft.Common.targets:60,
    // review 1059 D1) — so the nearest targets' plain definition is the
    // last one standing: it names `../c/c.csproj`, which declares
    // net10.0, and the write's net8.0 diverges and refuses. Ranked
    // after the nearest targets, the extension file's `../b/b.csproj`
    // (net8.0) would win and the write would be clean.
    [Fact]
    public async Task The_extension_targets_ranks_before_the_nearest_targets_which_winsAsync()
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject>../c/c.csproj</OtherProject>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/obj/a.csproj.g.targets", Props("OtherProject", "../b/b.csproj")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net10.0")));

        Assert.Equal(["src/b/b.csproj", "src/c/c.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:6 {CrossWriteTail}"],
            result.Problems);
    }

    // The props side: the project's own `obj` extension props are
    // imported BEFORE `Directory.Packages.props` (Microsoft.Common.props:74
    // then NuGet.props:127, review 1059 D1), so the packages file's
    // plain definition is the later one and wins: `../c/c.csproj`,
    // net10.0, equal to the write. Ranked the other way the extension
    // file's `../b/b.csproj` (net8.0) would win and the write would
    // refuse.
    [Fact]
    public async Task The_extension_props_ranks_before_the_packages_file_which_winsAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net10.0"));

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/Directory.Packages.props", Props("OtherProject", "../c/c.csproj")),
            ("src/a/obj/a.csproj.g.props", Props("OtherProject", "../b/b.csproj")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj", "src/c/c.csproj"], Paths(result));
    }

    // ---- the cross-project write: the imports an evaluated file carries (review 1059, D2)

    private const string TargetsChainIdiom =
        "<Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.targets', '$(MSBuildThisFileDirectory)../'))\" />";

    // The chain-up idiom: the nearest targets defines `OtherProject`
    // (b, net8.0) and THEN chains to the root targets, which redefines it
    // (c, net10.0). The root's definition comes later in the evaluation
    // and wins, so the write's moniker is judged against c.
    [Theory]
    [InlineData("net10.0", true)]
    [InlineData("net8.0", false)]
    public async Task The_chain_up_idiom_splices_the_root_targets_in_place_and_its_definition_winsAsync(string moniker, bool clean)
    {
        string nearest = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject>../b/b.csproj</OtherProject>",
            "</PropertyGroup>",
            TargetsChainIdiom,
            "<Target Name=\"T\">",
            Write("$(OtherProject)", moniker),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Props("OtherProject", "../c/c.csproj")),
            ("src/a/Directory.Build.targets", nearest),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net10.0")));

        AssertWriteVerdict(result, clean, "src/a/Directory.Build.targets:7");
    }

    // The literal import: the nearest targets defines `OtherProject`
    // (b, net8.0), then imports a tracked file beside it that redefines
    // it (c, net10.0); the imported definition comes later and wins.
    [Theory]
    [InlineData("net10.0", true)]
    [InlineData("net8.0", false)]
    public async Task A_literal_import_splices_in_place_and_its_definition_winsAsync(string moniker, bool clean)
    {
        string nearest = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject>../b/b.csproj</OtherProject>",
            "</PropertyGroup>",
            Import("defs.props"),
            "<Target Name=\"T\">",
            Write("$(OtherProject)", moniker),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", nearest),
            ("src/a/defs.props", Props("OtherProject", "../c/c.csproj")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net10.0")));

        AssertWriteVerdict(result, clean, "src/a/Directory.Build.targets:7");
    }

    // The refuse-arm: an evaluated file that carries an import NEITHER
    // recognizer admits leaves the lookup unable to see behind it, so the
    // `$(Name)` write refuses, though the name is a plain literal that
    // would clear the equal-moniker arm.
    [Fact]
    public async Task An_import_neither_recognizer_admits_refuses_the_name_lookupAsync()
    {
        string nearest = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject>../b/b.csproj</OtherProject>",
            "</PropertyGroup>",
            Import("$(Elsewhere)/x.targets"),
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", nearest),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
        Assert.Contains(
            $"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:7 {CrossWriteTail}",
            result.Problems,
            StringComparer.Ordinal);
    }

    private static void AssertWriteVerdict(HeadProjectsResult result, bool clean, string at)
    {
        if (clean)
        {
            Assert.Empty(result.Problems);
            Assert.Contains("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
            return;
        }

        Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
        Assert.Equal([$"src/a/a.csproj: the MSBuild task at {at} {CrossWriteTail}"], result.Problems);
    }

    // The project's own file is IN the set (ruling 3): its body stands
    // between the props chain and the `.targets` side in MSBuild's
    // evaluation order, so a name it alone defines is the set's one
    // literal, and the write is judged by it — an equal moniker exempts
    // the write, a diverging one refuses it. The outside-the-lookup
    // residual of the earlier rounds is gone.
    [Fact]
    public async Task A_name_defined_only_in_the_projects_own_file_joins_the_set_and_is_judgedAsync()
    {
        string targets = InTarget(Write("$(OtherProject)", "net8.0"));
        string project = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<OtherProject>../b/b.csproj</OtherProject>",
            "<TargetFramework>net10.0</TargetFramework>",
            "</PropertyGroup>",
            "</Project>");

        HeadProjectsResult equal = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", project),
            ("src/b/b.csproj", Tf("net8.0")));
        HeadProjectsResult diverging = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", project),
            ("src/b/b.csproj", Tf("net10.0")));

        Assert.Empty(equal.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(equal));
        Assert.Equal(["src/b/b.csproj"], Paths(diverging));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            diverging.Problems);
    }

    // ---- the cross-project write: the base a literal entry resolves against (review r43, M1)

    // A literal entry names a target the way MSBuild names one: the
    // item spec is resolved against the project the build is on, not
    // against the file the task call sits in. The two bases differ
    // here — the write sits in the root targets, the project the walk
    // is on stands under `src/a` — and the tree carries both twins of
    // the name: `b.csproj` at the root and `b.csproj` under `src/a`.
    // The write is judged against the twin under the project, and the
    // moniker it writes diverges from that twin's own declaration:
    // the write refuses. The base the writing file's own directory
    // would give reads the root twin instead, whose declaration
    // equals the written moniker and lets the write through — the row
    // discriminates the two bases.
    [Fact]
    public async Task A_literal_entry_resolves_against_the_walked_project_and_reads_the_twin_thereAsync()
    {
        string targets = InTarget(Write("b.csproj", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("b.csproj", Tf("net8.0")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/a/b.csproj", Tf("net10.0")));

        Assert.Equal(
            [
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/a/b.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}",
            ],
            result.Problems);
        Assert.Equal(["b.csproj"], Paths(result));
    }

    // The same shape with the moniker the twin under the project
    // declares: the write is judged against `src/a/b.csproj` and the
    // two monikers are equal, so the projects under `src/a` are clean.
    // The root twin is judged against itself — its own base is the
    // root — and its declaration diverges from the written moniker, so
    // it refuses: the two rows together read the base each project
    // carries.
    [Fact]
    public async Task A_literal_entry_equal_to_the_twin_under_the_walked_project_exempts_the_walked_projectAsync()
    {
        string targets = InTarget(Write("b.csproj", "net10.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("b.csproj", Tf("net8.0")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/a/b.csproj", Tf("net10.0")));

        Assert.Equal(
            [$"b.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/a/b.csproj"], Paths(result));
    }

    // The one exception the base has: an entry the
    // `$(MSBuildThisFileDirectory)` token anchors keeps the directory
    // of the file the entry is written in — the root targets' own
    // directory here — so the write is judged against the ROOT twin,
    // whose declaration equals the written moniker, and every project
    // is clean. The project's own base would have read the twin under
    // `src/a` and refused the two projects there: the row pins the
    // anchored exception.
    [Fact]
    public async Task An_anchored_literal_entry_keeps_the_writing_files_own_baseAsync()
    {
        string targets = InTarget(Write("$(MSBuildThisFileDirectory)b.csproj", "net8.0"));

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("b.csproj", Tf("net8.0")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/a/b.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["b.csproj", "src/a/a.csproj", "src/a/b.csproj"], Paths(result));
    }

    // ---- the response file and the file that will not parse

    [Fact]
    public async Task A_response_file_is_judged_on_its_whole_textAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.rsp", "-p:TargetFramework=net8.0\n"),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'Directory.Build.rsp' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    [Fact]
    public async Task A_targets_that_will_not_parse_keeps_its_own_refusalAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", "<Project><Target></Project>"),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        string problem = Assert.Single(result.Problems);
        Assert.StartsWith("src/a/a.csproj: Directory.Build.targets: not well-formed XML: ", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_targets_that_will_not_parse_and_mentions_the_property_fails_closed_on_both_countsAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", "<Project><TargetFramework></Project>"),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(2, result.Problems.Count);
        Assert.Equal(
            "src/a/a.csproj: 'Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks",
            result.Problems[0]);
        Assert.StartsWith("src/a/a.csproj: Directory.Build.targets: not well-formed XML: ", result.Problems[1], StringComparison.Ordinal);
    }

    // ---- the parameter of an inline task

    [Fact]
    public async Task A_watched_name_an_inline_task_parameter_declares_is_no_problemAsync()
    {
        string targets = Lines(
            "<Project>",
            "<UsingTask TaskName=\"T\" TaskFactory=\"RoslynCodeTaskFactory\" AssemblyFile=\"$(MSBuildBinPath)/x.dll\">",
            "<ParameterGroup>",
            "<BaseIntermediateOutputPath ParameterType=\"System.String\" Required=\"true\" />",
            "</ParameterGroup>",
            "</UsingTask>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_framework_named_inline_task_parameter_declares_no_frameworkAsync()
    {
        string targets = Lines(
            "<Project>",
            "<UsingTask TaskName=\"T\" TaskFactory=\"RoslynCodeTaskFactory\" AssemblyFile=\"$(MSBuildBinPath)/x.dll\">",
            "<ParameterGroup>",
            "<TargetFramework ParameterType=\"System.String\" Required=\"true\" />",
            "</ParameterGroup>",
            "</UsingTask>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    [Fact]
    public async Task A_watched_name_a_property_under_a_Target_defines_is_still_refusedAsync()
    {
        string targets = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<PropertyGroup>",
            "<BaseIntermediateOutputPath>x</BaseIntermediateOutputPath>",
            "</PropertyGroup>",
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the property 'BaseIntermediateOutputPath' at Directory.Build.targets:4 {WatchedTail}"],
            result.Problems);
    }

    // ---- R-f: the Exec inside a Target (ruling 2)

    // An `Exec` inside a `Target` whose command names a build — the
    // moniker's spellings, the framework switches, the build drivers —
    // refuses: the command line may carry a `-p:` the gate never sees.
    [Theory]
    [InlineData("dotnet build -p:TargetFramework=net9.0")]
    [InlineData("dotnet msbuild -p:TargetFramework=net9.0")]
    [InlineData("msbuild -p:TargetFramework=net9.0")]
    [InlineData("dotnet build -f net9.0")]
    [InlineData("dotnet build --framework net9.0")]
    [InlineData("echo TargetFramework")]
    public async Task An_Exec_whose_command_names_a_build_refusesAsync(string command)
    {
        string targets = Lines("<Project>", "<Target Name=\"T\">", $"<Exec Command=\"{command}\" />", "</Target>", "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the Exec task at Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // R-f: an `Exec` whose command names none of the build tokens is
    // the stated boundary of a static reader — not a refusal.
    [Fact]
    public async Task An_Exec_whose_command_names_no_build_is_cleanAsync()
    {
        string targets = Lines("<Project>", "<Target Name=\"T\">", "<Exec Command=\"echo hello\" />", "</Target>", "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    // The expansion belt (review r45, M1): a `Command` that carries an
    // expansion token — `$(`, `@(`, `%(` — refuses though its raw text
    // names no build, for MSBuild expands the tokens before the process
    // runs and the executed command is not the text the gate reads: the
    // plain top-level `Cmd` the `$(` reaches spells the whole build.
    [Theory]
    [InlineData("$(Cmd)")]
    [InlineData("@(Cmd)")]
    [InlineData("%(Cmd)")]
    public async Task An_Exec_whose_command_carries_an_expansion_token_refusesAsync(string command)
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<Cmd>dotnet build -p:TargetFramework=net9.0</Cmd>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            $"<Exec Command=\"{command}\" />",
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the Exec task at Directory.Build.targets:6 {CrossWriteTail}"],
            result.Problems);
    }

    // ---- R-f: the UsingTask with a TaskFactory (ruling 2)

    // A `UsingTask` that carries a `TaskFactory` refuses when its body —
    // the element's whole text, the `<Code>` included — names one of the
    // escape tokens, the shapes a cross-project build spells in code.
    [Theory]
    [InlineData("BuildProjectFile")]
    [InlineData("BuildProjectFilesInParallel")]
    [InlineData("TargetFramework")]
    [InlineData("targetframeworks")]
    public async Task A_UsingTask_body_naming_an_escape_token_refusesAsync(string token)
    {
        string targets = Lines(
            "<Project>",
            "<UsingTask TaskName=\"T\" TaskFactory=\"RoslynCodeTaskFactory\" AssemblyFile=\"$(MSBuildBinPath)/x.dll\">",
            "<Task>",
            $"<Code><![CDATA[object o = \"{token}\";]]></Code>",
            "</Task>",
            "</UsingTask>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the UsingTask 'T' at Directory.Build.targets:2 carries a TaskFactory, an inline code task the gate does not read"],
            result.Problems);
    }

    // R-f: a `UsingTask` that registers a task from an assembly — no
    // `TaskFactory`, no inline body — is collected as nothing, whatever
    // its parameter declarations name.
    [Fact]
    public async Task A_UsingTask_without_a_TaskFactory_is_cleanAsync()
    {
        string targets = Lines(
            "<Project>",
            "<UsingTask TaskName=\"T\" AssemblyFile=\"$(MSBuildBinPath)/x.dll\">",
            "<ParameterGroup>",
            "<TargetFramework ParameterType=\"System.String\" Required=\"true\" />",
            "</ParameterGroup>",
            "</UsingTask>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    // ---- R-d: the item metadata the task binds (issue #993)

    // The five metadata names the .NET 10 `MSBuild` task binds from the
    // items of its `Projects` list, on ANY item — a top-level
    // `ItemGroup`'s included — naming a property outside the allowlist
    // (a framework spelling included) are the strays the walk refuses,
    // judged from the file's text alone.
    [Theory]
    [InlineData("Properties=\"TargetFramework=meta4\"")]
    [InlineData("AdditionalProperties=\"TargetFramework=meta4\"")]
    [InlineData("UndefineProperties=\"TargetFramework\"")]
    [InlineData("SetTargetFramework=\"net9.0\"")]
    [InlineData("GlobalPropertiesToRemove=\"TargetFramework\"")]
    public async Task Item_metadata_naming_outside_the_allowlist_refusesAsync(string metadata)
    {
        string targets = Lines(
            "<Project>",
            "<ItemGroup>",
            $"<P Include=\"p.proj\" {metadata} />",
            "</ItemGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        string name = metadata[..metadata.IndexOf('=', StringComparison.Ordinal)];
        Assert.Equal(
            [$"src/a/a.csproj: the '{name}' item metadata at Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // The probe shape of the ruling: the item carrying the metadata is
    // the one the write's `@(P)` list expands, and the metadata stray is
    // the first problem the file's text alone answers, the write's own
    // refusal the one after it.
    [Fact]
    public async Task An_item_metadata_stray_and_the_write_expanding_the_item_refuse_togetherAsync()
    {
        string targets = Lines(
            "<Project>",
            "<ItemGroup>",
            "<P Include=\"p.proj\" AdditionalProperties=\"TargetFramework=meta4\" />",
            "</ItemGroup>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"@(P)\" Targets=\"GetTargetPath\" />",
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                $"src/a/a.csproj: the 'AdditionalProperties' item metadata at Directory.Build.targets:3 {CrossWriteTail}",
                $"src/a/a.csproj: the MSBuild task at Directory.Build.targets:6 {CrossWriteTail}",
            ],
            result.Problems);
    }

    // The child-element form of the metadata, on an item under a
    // `Target`'s own `ItemGroup`: the same stray, the item's own place.
    [Fact]
    public async Task Item_metadata_as_a_child_element_under_a_Target_refusesAsync()
    {
        string targets = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<ItemGroup>",
            "<P Include=\"p.proj\">",
            "<Properties>TargetFramework=meta7</Properties>",
            "</P>",
            "</ItemGroup>",
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the 'Properties' item metadata at Directory.Build.targets:5 {CrossWriteTail}"],
            result.Problems);
    }

    // A `ProjectReference`'s `SetTargetFramework` (review minor 9): the
    // metadata binds at evaluation time, outside any `Target`, and the
    // stray refuses all the same.
    [Fact]
    public async Task A_ProjectReference_SetTargetFramework_refusesAsync()
    {
        string targets = Lines(
            "<Project>",
            "<ItemGroup>",
            "<ProjectReference Include=\"../b/b.csproj\" SetTargetFramework=\"net9.0\" />",
            "</ItemGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the 'SetTargetFramework' item metadata at Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // R-d's clean edge: metadata whose every name is `Configuration` or
    // `Platform` names nothing the contract refuses and is not
    // collected.
    [Fact]
    public async Task Item_metadata_naming_only_allowlisted_names_is_cleanAsync()
    {
        string targets = Lines(
            "<Project>",
            "<ItemGroup>",
            "<P Include=\"p.proj\" Properties=\"Configuration=Debug;Platform=AnyCPU\" />",
            "</ItemGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    // R-f (review 1059, C): MSBuild resolves a task name ignoring case
    // and by the last segment of a dotted name, so `<exec>` and the
    // fully qualified `<Microsoft.Build.Tasks.Exec>` both run the Exec
    // task and refuse as it does. (The structural elements — `Target`,
    // `UsingTask` — stay ordinal: MSBuild errors on `<target>` with
    // MSB4067, so no committed file can carry it and no row pins it.)
    [Theory]
    [InlineData("exec")]
    [InlineData("EXEC")]
    [InlineData("Microsoft.Build.Tasks.Exec")]
    public async Task An_Exec_spelled_in_another_case_or_fully_qualified_refusesAsync(string element)
    {
        string targets = Lines("<Project>", "<Target Name=\"T\">", $"<{element} Command=\"dotnet build -p:TargetFramework=net9.0\" />", "</Target>", "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the Exec task at Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // R-f (review 1059, minor): a `Code` element with a `Source`
    // attribute keeps the task's body in an external file the scan never
    // sees, so the `UsingTask` refuses though its text names no token.
    [Fact]
    public async Task A_UsingTask_whose_Code_names_an_external_Source_refusesAsync()
    {
        string targets = Lines(
            "<Project>",
            "<UsingTask TaskName=\"T\" TaskFactory=\"RoslynCodeTaskFactory\" AssemblyFile=\"$(MSBuildBinPath)/x.dll\">",
            "<Task>",
            "<Code Type=\"Class\" Language=\"cs\" Source=\"T.cs\" />",
            "</Task>",
            "</UsingTask>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(("Directory.Build.targets", targets), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the UsingTask 'T' at Directory.Build.targets:2 carries a TaskFactory, an inline code task the gate does not read"],
            result.Problems);
    }

    // ---- the six import hooks (review 1059, E)

    // The four `Custom*DirectoryBuild*` names and the two extension
    // switches move or drop imports the gate reads or ranks: a
    // definition of one, anywhere, is the watched-name refusal.
    [Theory]
    [InlineData("CustomBeforeDirectoryBuildProps")]
    [InlineData("CustomAfterDirectoryBuildProps")]
    [InlineData("CustomBeforeDirectoryBuildTargets")]
    [InlineData("CustomAfterDirectoryBuildTargets")]
    [InlineData("ImportProjectExtensionProps")]
    [InlineData("ImportProjectExtensionTargets")]
    public async Task A_definition_of_an_import_hook_is_a_watched_name_refusalAsync(string hook)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Props(hook, "x")),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the property '{hook}' at Directory.Build.targets:3 {WatchedTail}"],
            result.Problems);
    }

    // ---- the framework-silent write (review 1059, F)

    // The inner builds of a multi-moniker carrier each run with a global
    // `TargetFramework` a framework-silent write would pass through
    // untouched, so the write refuses against the carrier...
    [Fact]
    public async Task A_framework_silent_write_on_a_multi_moniker_carrier_refusesAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Release\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net8.0;net10.0", "TargetFrameworks")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // ...and stays clean on a carrier declaring the singular
    // `TargetFramework`.
    [Fact]
    public async Task A_framework_silent_write_on_a_single_moniker_carrier_is_cleanAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Release\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
    }

    // The plural spelling cross-targets whatever the count: a one-entry
    // `TargetFrameworks` still runs its inner builds with the global.
    [Fact]
    public async Task A_framework_silent_write_on_a_one_entry_plural_carrier_refusesAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Release\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0", "TargetFrameworks")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // A project declaring no framework is no singular carrier: the
    // silent write serving it fails closed.
    [Fact]
    public async Task A_framework_silent_write_serving_a_project_declaring_nothing_refusesAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Release\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", "<Project><PropertyGroup/></Project>"),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Contains(
            $"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}",
            result.Problems,
            StringComparer.Ordinal);
        Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
    }

    // G1: the F arm wants the SINGULAR name stripped on a plural carrier.
    [Fact]
    public async Task A_plural_carrier_removing_only_the_plural_name_refusesAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Release\" RemoveProperties=\"TargetFrameworks\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net8.0;net10.0", "TargetFrameworks")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Equal(["src/b/b.csproj"], Paths(result));
        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    [Fact]
    public async Task A_plural_carrier_removing_the_singular_name_is_cleanAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Release\" RemoveProperties=\"TargetFramework\" />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net8.0;net10.0", "TargetFrameworks")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
    }

    // ---- the conditioned import in the lookup set (review 1059, G3)

    private const string Redefinition = "../c/c.csproj";

    // A conditioned import AFTER the plain definition may redefine the
    // name at evaluation time: the entry refuses; BEFORE it, the plain
    // definition overrides and the import is dead.
    [Theory]
    [InlineData("true", true)]
    [InlineData("'$(Configuration)' != 'x'", true)]
    [InlineData("true", false)]
    [InlineData("'$(Configuration)' != 'x'", false)]
    public async Task A_conditioned_import_redefining_the_name_refuses_only_after_the_plain_definitionAsync(string condition, bool after)
    {
        const string definition = "<PropertyGroup><OtherProject>../b/b.csproj</OtherProject></PropertyGroup>";
        string import = Import("redef.props", condition);
        string targets = Lines(
            "<Project>",
            after ? definition : import,
            after ? import : definition,
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/redef.props", Props("OtherProject", Redefinition)),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        if (after)
        {
            Assert.Equal(
                [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:5 {CrossWriteTail}"],
                result.Problems);
            Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
        }
        else
        {
            Assert.Empty(result.Problems);
            Assert.Contains("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
        }
    }

    // An in-Target redefinition inside a conditioned import refuses,
    // wherever the import sits.
    [Theory]
    [InlineData("<Target Name=\"U\"><PropertyGroup><OtherProject>../c/c.csproj</OtherProject></PropertyGroup></Target>")]
    [InlineData("<Target Name=\"U\"><MSBuild Projects=\"../c/c.csproj\"><Output TaskParameter=\"TargetOutputs\" PropertyName=\"OtherProject\" /></MSBuild></Target>")]
    public async Task An_in_Target_redefinition_inside_a_conditioned_import_refusesAsync(string body)
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup><OtherProject>../b/b.csproj</OtherProject></PropertyGroup>",
            Import("redef.props", "true"),
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/redef.props", Lines("<Project>", body, "</Project>")),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        Assert.NotEmpty(result.Problems);
        Assert.All(result.Problems, p => Assert.StartsWith("src/a/a.csproj:", p, StringComparison.Ordinal));
        Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
    }

    // The body side: the project's own plain definition, then a
    // conditioned import that redefines the name.
    [Fact]
    public async Task A_conditioned_import_after_the_bodys_definition_refusesAsync()
    {
        string project = Lines(
            "<Project>",
            "<PropertyGroup><OtherProject>../b/b.csproj</OtherProject><TargetFramework>net10.0</TargetFramework></PropertyGroup>",
            Import("redef.props", "true"),
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", InTarget(Write("$(OtherProject)", "net8.0"))),
            ("src/a/redef.props", Props("OtherProject", Redefinition)),
            ("src/a/a.csproj", project),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
        Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
    }

    // The Exists-same-path import in the lookup set: a relative Exists
    // resolves against the importing file's own directory, the base the
    // Project value resolves against too (review r50 delta, M1: refuted),
    // so the unanchored spelling names one file on both sides exactly as
    // the token-anchored one does. Both are provably true, followed, and
    // their redefinition overrides the plain definition.
    [Theory]
    [InlineData("src/a/redef.props")]
    [InlineData("$(MSBuildThisFileDirectory)src/a/redef.props")]
    public async Task An_Exists_same_path_import_in_the_lookup_is_followed_anchored_or_notAsync(string project)
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup><OtherProject>../b/b.csproj</OtherProject></PropertyGroup>",
            Import(project, $"Exists('{project}')"),
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/redef.props", Props("OtherProject", Redefinition)),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Contains("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
    }

    // The props-chain side: a conditioned import after the chain's plain
    // definition.
    [Fact]
    public async Task A_conditioned_import_after_the_props_chains_definition_refusesAsync()
    {
        string props = Lines(
            "<Project>",
            "<PropertyGroup><OtherProject>../b/b.csproj</OtherProject></PropertyGroup>",
            Import("redef.props", "true"),
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.props", props),
            ("src/a/Directory.Build.targets", InTarget(Write("$(OtherProject)", "net8.0"))),
            ("src/a/redef.props", Props("OtherProject", Redefinition)),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        Assert.Equal(
            [$"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
        Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
    }

    // ---- the Set* metadata on a ProjectReference (review 1059, G4)

    [Theory]
    [InlineData("SetConfiguration", "Configuration=Debug;TargetFramework=net45", true)]
    [InlineData("SetConfiguration", "Configuration=Debug", false)]
    [InlineData("SetPlatform", "Platform=x64", false)]
    [InlineData("SetPlatform", "TargetFramework=net8.0", true)]
    public async Task A_ProjectReference_Set_metadata_refuses_only_when_it_names_the_frameworkAsync(string name, string value, bool refuses)
    {
        string targets = Lines(
            "<Project>",
            "<ItemGroup>",
            $"<ProjectReference Include=\"../b/b.csproj\" {name}=\"{value}\" />",
            "</ItemGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")));

        if (refuses)
        {
            Assert.Equal(
                [$"src/a/a.csproj: the '{name}' item metadata at src/a/Directory.Build.targets:3 {CrossWriteTail}"],
                result.Problems);
        }
        else
        {
            Assert.Empty(result.Problems);
            Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
        }
    }

    // The clean removal: a name list stripping a framework spelling —
    // alone or beside the solution globals — leaves the child the build
    // the static reader reads, so the write is clean even on a
    // multi-moniker carrier.
    [Theory]
    [InlineData("RemoveProperties=\"TargetFramework\"")]
    [InlineData("RemoveProperties=\"BuildingSolutionFile;SolutionDir;TargetFramework\"")]
    public async Task A_write_removing_the_framework_global_is_cleanAsync(string attributes)
    {
        string targets = InTarget($"<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Release\" {attributes} />");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net8.0;net10.0", "TargetFrameworks")),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj"], Paths(result));
    }

    // A shared file serves every project below it and is asked once per
    // project, each walk naming itself the carrier: the multi-moniker
    // project's walk refuses, the single-moniker project's stays clean.
    [Fact]
    public async Task A_framework_silent_write_in_a_shared_file_refuses_only_the_multi_moniker_carrierAsync()
    {
        string targets = InTarget("<MSBuild Projects=\"$(MSBuildThisFileDirectory)src/b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Release\" />");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/multi/m.csproj", Tf("net8.0;net10.0", "TargetFrameworks")),
            ("src/single/s.csproj", Tf("net10.0")));

        Assert.Equal(["src/b/b.csproj", "src/single/s.csproj"], Paths(result));
        Assert.Equal(
            [$"src/multi/m.csproj: the MSBuild task at Directory.Build.targets:3 {CrossWriteTail}"],
            result.Problems);
    }

    // ---- R-e: the solution-level build files (issue #993)

    // A tree that carries a solution-level build file — anywhere —
    // refuses whole: a solution build imports it around every project
    // wherever it sits, and the gate reads none of them.
    [Theory]
    [InlineData("Directory.Solution.props")]
    [InlineData("Directory.Solution.targets")]
    [InlineData("before.x.sln.targets")]
    [InlineData("after.x.sln.targets")]
    public async Task A_tree_carrying_a_solution_level_build_file_refuses_wholeAsync(string name)
    {
        HeadProjectsResult result = await ReadAsync((name, "<Project />"), ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"the head carries solution-level build files the gate does not read ({name}); nothing was read"],
            result.Problems);
    }

    // ---- the literal import: the shape this repository has

    // The write names the moniker literally: a list that carries an
    // expansion token is one the gate cannot read (review r40, M1) — the
    // shape this repository has, `Configuration=$(Configuration)`, is such a
    // list, and the row below pins that shape's own verdict.
    private const string ThisRepositoryWrite =
        "<MSBuild Projects=\"$(_Sy11aArchitectureCsproj)\" Targets=\"GetTargetPath\" Properties=\"Configuration=Debug;TargetFramework=netstandard2.0\">";

    // The shape this repository has, with the list the gate cannot read:
    // the write refuses, for the moniker the equality would clear is one
    // the gate never sees (review r40, M1).
    private const string ThisRepositoryWriteUnreadable =
        "<MSBuild Projects=\"$(_Sy11aArchitectureCsproj)\" Targets=\"GetTargetPath\" Properties=\"Configuration=$(Configuration);TargetFramework=netstandard2.0\">";

    // The inline task the repository's targets import, its body naming
    // none of the escape tokens (ruling 2): an innocent body is the
    // stated boundary of a static reader and is collected as nothing.
    private static string ThisRepositoryImportedTargets()
    {
        return Lines(
            "<Project>",
            "<UsingTask TaskName=\"Sy11aComputeGeneratedCodeLines\" TaskFactory=\"RoslynCodeTaskFactory\" AssemblyFile=\"$(MSBuildBinPath)/Microsoft.Build.Tasks.Core.dll\">",
            "<ParameterGroup>",
            "<CompileItems ParameterType=\"Microsoft.Build.Framework.ITaskItem[]\" Required=\"true\" />",
            "<BaseIntermediateOutputPath ParameterType=\"System.String\" Required=\"true\" />",
            "</ParameterGroup>",
            "<Task>",
            "<Code><![CDATA[string content = \"CompileItems\";]]></Code>",
            "</Task>",
            "</UsingTask>",
            "</Project>");
    }

    [Fact]
    public async Task A_targets_that_imports_a_tracked_file_the_way_this_repository_does_is_no_problemAsync()
    {
        // The name the write expands is the repository's own: one
        // top-level literal the `$(MSBuildThisFileDirectory)` token
        // anchors, so the piece it contributes keeps the defining
        // file's own directory and names the architecture project,
        // which declares the written moniker.
        string targets = Lines(
            "<Project>",
            "<Import Project=\"src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.targets\" Condition=\"'$(Sy11aSelfPolicyApplies)' == 'true'\" />",
            "<PropertyGroup>",
            "<_Sy11aArchitectureCsproj>$(MSBuildThisFileDirectory)src/Sy11a.Analyzers.Architecture/Sy11a.Analyzers.Architecture.csproj</_Sy11aArchitectureCsproj>",
            "</PropertyGroup>",
            "<Target Name=\"_Sy11aLoadArchitectureAnalyzerSet\" BeforeTargets=\"BeforeCompile;CoreCompile\" DependsOnTargets=\"ResolveProjectReferences\" Condition=\"'$(Sy11aSelfPolicyApplies)' == 'true'\">",
            ThisRepositoryWrite,
            "<Output TaskParameter=\"TargetOutputs\" PropertyName=\"_Sy11aArchitectureTargetPath\" />",
            "</MSBuild>",
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.targets", ThisRepositoryImportedTargets()),
            ("src/Sy11a.Analyzers.Architecture/Sy11a.Analyzers.Architecture.csproj", Tf("netstandard2.0")),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(
            ["src/Sy11a.Analyzers.Architecture/Sy11a.Analyzers.Architecture.csproj", "src/a/a.csproj"],
            Paths(result));
    }

    // The shape this repository has, with the list the gate cannot read:
    // the write refuses, for the moniker the equality would clear is one
    // the gate never sees (review r40, M1).
    [Fact]
    public async Task A_targets_that_names_the_framework_in_a_list_the_gate_cannot_read_refusesAsync()
    {
        string targets = Lines(
            "<Project>",
            "<Import Project=\"src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.targets\" Condition=\"'$(Sy11aSelfPolicyApplies)' == 'true'\" />",
            "<Target Name=\"_Sy11aLoadArchitectureAnalyzerSet\" BeforeTargets=\"BeforeCompile;CoreCompile\" DependsOnTargets=\"ResolveProjectReferences\" Condition=\"'$(Sy11aSelfPolicyApplies)' == 'true'\">",
            ThisRepositoryWriteUnreadable,
            "<Output TaskParameter=\"TargetOutputs\" PropertyName=\"_Sy11aArchitectureTargetPath\" />",
            "</MSBuild>",
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.targets", ThisRepositoryImportedTargets()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the MSBuild task at Directory.Build.targets:4 may set another project's target frameworks"],
            result.Problems);
    }

    [Fact]
    public async Task The_file_the_import_names_is_read_and_checkedAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import("src/x/x.targets"))),
            ("src/x/x.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'src/x/x.targets' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    [Fact]
    public async Task The_file_the_import_names_is_checked_for_the_watched_names_tooAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import("src/x/x.targets"))),
            ("src/x/x.targets", "<Project>\n<PropertyGroup>\n<CustomAfterMicrosoftCommonTargets>x</CustomAfterMicrosoftCommonTargets>\n</PropertyGroup>\n</Project>\n"),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the property 'CustomAfterMicrosoftCommonTargets' at src/x/x.targets:3 {WatchedTail}"],
            result.Problems);
    }

    // ---- the literal import: the condition

    [Theory]
    [InlineData("'$(Prop)' == 'true'")]
    [InlineData("'$(Prop)' == 'true' AND '$(Other)' == 'false'")]
    [InlineData("Exists('src/x/x.targets')")]
    public async Task A_condition_that_names_no_watched_property_lets_the_import_be_followedAsync(string condition)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import("src/x/x.targets", condition))),
            ("src/x/x.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'src/x/x.targets' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    [Theory]
    [InlineData("'$(TargetFramework)' == 'net10.0'")]
    [InlineData("'$(CustomAfterMicrosoftCommonTargets)' == 'x'")]
    public async Task A_condition_that_names_the_framework_or_a_watched_property_refuses_the_importAsync(string condition)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import("src/x/x.targets", condition))),
            ("src/x/x.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.targets:2 imports a file the gate does not read"],
            result.Problems);
    }

    // ---- the import's place (#1066, #1067, review #1090 M1, M2, N1)

    private const string ChainIdiom = "$([MSBuild]::GetPathOfFileAbove('Directory.Build.targets', '$(MSBuildThisFileDirectory)../'))";

    private const string NotRead = "src/a/a.csproj: the Import at Directory.Build.targets:3 imports a file the gate does not read";

    // An Import under a Choose branch is an evaluation error (MSB4067): the file never evaluates, so the walk refuses
    // the place by name before judging anything in it - the file is not followed.
    [Theory]
    [InlineData("<Choose>", "<When Condition=\"'$(LoadShared)' == 'true'\">", "</When>", "</Choose>", "When")]
    [InlineData("<Choose>", "<When Condition=\"a\"><PropertyGroup/></When><Otherwise>", "</Otherwise>", "</Choose>", "Otherwise")]
    [InlineData("<Choose>", "<When>", "</When>", "</Choose>", "When")]
    public async Task An_import_under_a_Choose_branch_is_refused_by_nameAsync(string choose, string branch, string endBranch, string endChoose, string place)
    {
        string targets = Lines("<Project>", choose, branch, Import("src/x/x.targets"), endBranch, endChoose, "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/x/x.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the Import at Directory.Build.targets:4 sits inside a {place}, an element that takes no Import (MSB4067), so the gate refuses it"],
            result.Problems);
    }

    // The idiom the gate follows when plain is refused under a conditioned ImportGroup: the group's Condition makes
    // the import conditioned, and a conditioned chain import is no idiom.
    [Fact]
    public async Task The_chain_idiom_under_a_conditioned_ImportGroup_is_refusedAsync()
    {
        string targets = Lines(
            "<Project>",
            "<ImportGroup Condition=\"'$(LoadShared)' == 'true'\">",
            Import(ChainIdiom),
            "</ImportGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal([NotRead], result.Problems);
    }

    // A group whose Condition names the framework: every literal Import in it carries that text as a part, so each is
    // an offender - the plain one and the one with its own clean condition alike.
    [Theory]
    [InlineData(null)]
    [InlineData("Exists('src/x/x.targets')")]
    public async Task A_literal_import_under_a_ImportGroup_that_names_the_framework_is_refusedAsync(string? own)
    {
        string targets = Lines(
            "<Project>",
            "<ImportGroup Condition=\"'$(TargetFramework)' == 'net8.0'\">",
            Import("src/x/x.targets", own),
            "</ImportGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/x/x.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal([NotRead], result.Problems);
    }

    // The group's own part is judged alone (N1): an unclosed reference at the end of the group's Condition is
    // completed by the wrapper's parenthesis in the joined text, and must refuse as what it is.
    [Theory]
    [InlineData("'$(Foo' == 'x'")]
    [InlineData("$(Foo")]
    public async Task A_group_part_with_an_unclosed_reference_is_refused_not_admitted_by_the_wrapperAsync(string groupCondition)
    {
        string targets = Lines(
            "<Project>",
            $"<ImportGroup Condition=\"{groupCondition}\">",
            Import("src/x/x.targets", "Exists('src/x/x.targets')"),
            "</ImportGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", targets),
            ("src/x/x.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal([NotRead], result.Problems);
    }

    // ---- the literal import: the recursion and the dedupe

    [Fact]
    public async Task An_import_the_followed_file_carries_is_followed_tooAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import("src/a/a.targets"))),
            ("src/a/a.targets", Targets(Import("b.targets"))),
            ("src/a/b.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'src/a/b.targets' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    [Fact]
    public async Task A_file_two_imports_reach_is_checked_onceAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import("src/x/shared.targets"))),
            ("src/Directory.Build.targets", Targets(Import("x/shared.targets"))),
            ("src/x/shared.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'src/x/shared.targets' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    [Fact]
    public async Task A_file_that_imports_itself_is_checked_onceAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import("Directory.Build.targets"))),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Problems);
        Assert.Equal(["src/a/a.csproj"], Paths(result));
    }

    // ---- the literal import: the imports the recognizer does not answer for

    [Theory]
    [InlineData("$(MSBuildProjectDirectory)/x.targets")]
    [InlineData("$(SomeProperty)x.targets")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('x.targets', '$(MSBuildThisFileDirectory)../'))")]
    [InlineData("$([System.IO.Path]::Combine('x.targets'))")]
    [InlineData("x*.targets")]
    [InlineData("x?.targets")]
    [InlineData("/abs/x.targets")]
    [InlineData("C:/x.targets")]
    public async Task An_import_the_recognizer_does_not_answer_for_is_refused_as_it_wasAsync(string project)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import(project))),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.targets:2 imports a file the gate does not read"],
            result.Problems);
    }

    [Fact]
    public async Task An_import_that_carries_an_Sdk_attribute_is_refused_as_it_wasAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets("<Import Sdk=\"Microsoft.NET.Sdk\" Project=\"x.targets\" />")),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.targets:2 imports a file the gate does not read"],
            result.Problems);
    }

    // ---- the literal import: the spellings Windows normalizes away (issue #971)

    // Win32 reads `\` as a separator and strips from each name its trailing run
    // of `.` and space, so a hostile tree can track both twins and leave the
    // gate reading the inert one while the Windows build imports the other:
    // the recognizer refuses such a rest, and the import stays the one the
    // gate does not read.

    [Theory]
    [InlineData("sub\\x.targets")]
    [InlineData("a\\b\\c.props")]
    public async Task An_import_spelled_with_a_backslash_is_refused_as_the_gate_reads_no_fileAsync(string project)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import(project))),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.targets:2 imports a file the gate does not read"],
            result.Problems);
    }

    [Theory]
    [InlineData("a:b.props")]
    [InlineData("sub/a:b.props")]
    public async Task An_import_spelled_with_a_colon_is_refused_as_the_gate_reads_no_fileAsync(string project)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import(project))),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.targets:2 imports a file the gate does not read"],
            result.Problems);
    }

    [Theory]
    [InlineData("x.props.")]
    [InlineData("x.props ")]
    [InlineData("...")]
    public async Task An_import_spelled_with_a_name_Windows_strips_is_refused_as_the_gate_reads_no_fileAsync(string project)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import(project))),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.targets:2 imports a file the gate does not read"],
            result.Problems);
    }

    // ---- the literal import: the dot relatives, which Windows keeps verbatim

    [Theory]
    [InlineData("./x.targets")]
    [InlineData(".//x.targets")]
    public async Task A_literal_import_spelled_with_a_dot_segment_is_followedAsync(string project)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import(project))),
            ("x.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'x.targets' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    [Fact]
    public async Task A_literal_import_spelled_with_a_two_dot_segment_is_followedAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", Targets(Import("../x.targets"))),
            ("src/x.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'src/x.targets' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    [Fact]
    public async Task A_two_dot_that_leaves_the_repository_names_no_blobAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import("../x.targets"))),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.targets:2 names ../x.targets, which is not a blob in the repository"],
            result.Problems);
    }

    // ---- the literal import: the one that names no tracked file

    [Theory]
    [InlineData("x.targets")]
    [InlineData("src/x/x.targets")]
    [InlineData("../x.targets")]
    public async Task A_literal_import_that_names_no_tracked_file_is_refused_as_naming_oneAsync(string project)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(Import(project))),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [$"src/a/a.csproj: the Import at Directory.Build.targets:2 names {project}, {NamesNoBlob}"],
            result.Problems);
    }

    // ---- the project-side chain import is a survivor (review 1059 delta, H1)

    private const string PropsChainIdiom =
        "<Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" />";

    // The nearest props does not chain; the project's own file defines the
    // name (b, net8.0), carries the chain idiom, then declares its
    // framework. The project's flatten does not follow chains, so the
    // idiom import stands unread and the lookup refuses whole.
    [Fact]
    public async Task A_chain_idiom_in_the_projects_own_file_refuses_the_name_lookupAsync()
    {
        string project = Lines(
            "<Project>",
            "<PropertyGroup><Victim>../b/b.csproj</Victim></PropertyGroup>",
            PropsChainIdiom,
            "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/Directory.Build.props", Props("Victim", "../c/c.csproj")),
            ("src/a/Directory.Build.targets", InTarget(Write("$(Victim)", "net8.0"))),
            ("src/a/a.csproj", project),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net10.0")));

        Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
        Assert.Contains(
            $"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}",
            result.Problems,
            StringComparer.Ordinal);
    }

    // The same shape with the write in the project's own file.
    [Fact]
    public async Task A_chain_idiom_in_the_projects_own_file_refuses_a_write_the_project_carriesAsync()
    {
        string project = Lines(
            "<Project>",
            "<PropertyGroup><Victim>../b/b.csproj</Victim></PropertyGroup>",
            PropsChainIdiom,
            "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>",
            "<Target Name=\"T\">",
            Write("$(Victim)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/Directory.Build.props", Props("Victim", "../c/c.csproj")),
            ("src/a/a.csproj", project),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net10.0")));

        Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
        Assert.Contains(
            $"src/a/a.csproj: the MSBuild task at src/a/a.csproj:6 {CrossWriteTail}",
            result.Problems,
            StringComparer.Ordinal);
    }

    // The contrast: the chain only in the nearest props stays followed
    // and judged by it — the chain's definition (c, net10.0) is the
    // winner, so an equal moniker is clean and a diverging one refuses.
    [Theory]
    [InlineData("net10.0", true)]
    [InlineData("net8.0", false)]
    public async Task A_chain_idiom_in_the_nearest_props_stays_judged_by_the_chainAsync(string moniker, bool clean)
    {
        string nearest = Lines(
            "<Project>",
            "<PropertyGroup><Victim>../b/b.csproj</Victim></PropertyGroup>",
            PropsChainIdiom,
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/Directory.Build.props", Props("Victim", "../c/c.csproj")),
            ("src/a/Directory.Build.props", nearest),
            ("src/a/Directory.Build.targets", InTarget(Write("$(Victim)", moniker))),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net10.0")));

        AssertWriteVerdict(result, clean, "src/a/Directory.Build.targets:3");
    }

    // ---- the ImportGroup condition (the one-fold record: the group's condition and the import's own are one conjunction)

    private static string InGroup(string condition, string import)
        => $"<ImportGroup Condition=\"{condition}\">\n{import}\n</ImportGroup>";

    // A conditioned group's condition folds into the import, which is then
    // conditioned like any other: AFTER the plain definition it may
    // redefine the name at evaluation time, so the entry refuses; BEFORE
    // it, the plain definition overrides and the import is dead.
    [Theory]
    [InlineData("true", true)]
    [InlineData("'$(Configuration)' != 'x'", true)]
    [InlineData("true", false)]
    [InlineData("'$(Configuration)' != 'x'", false)]
    public async Task A_conditioned_ImportGroup_redefining_the_name_refuses_only_after_the_plain_definitionAsync(string condition, bool after)
    {
        const string definition = "<PropertyGroup><OtherProject>../b/b.csproj</OtherProject></PropertyGroup>";
        string group = InGroup(condition, Import("redef.props"));
        string targets = Lines(
            "<Project>",
            after ? definition : group,
            after ? group : definition,
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/redef.props", Props("OtherProject", Redefinition)),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        if (after)
        {
            AssertWriteVerdict(result, clean: false, at: "src/a/Directory.Build.targets:7");
        }
        else
        {
            Assert.Empty(result.Problems);
            Assert.Contains("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
        }
    }

    // The refusal is the conditioned import after the plain definition:
    // the gate cannot prove the group's condition, so the redefinition
    // (c, net10.0) is not taken as the winner and the plain definition
    // (b, net8.0) stands - the write's moniker (net10.0) disagrees with
    // it, so the write refuses. The pre-fold reading spliced the import,
    // read its redefinition as the winner and called the write clean: the
    // row that discriminates the fold from it.
    [Theory]
    [InlineData("false")]
    [InlineData("'$(Configuration)' == 'never'")]
    public async Task A_false_ImportGroup_around_a_redefinition_that_agrees_with_the_write_refuses_where_the_plain_definition_disagreesAsync(string condition)
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup><OtherProject>../b/b.csproj</OtherProject></PropertyGroup>",
            InGroup(condition, Import("redef.props")),
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net10.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/redef.props", Props("OtherProject", Redefinition)),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net10.0")));

        AssertWriteVerdict(result, clean: false, at: "src/a/Directory.Build.targets:7");
    }

    // Each part of the fold is judged alone: a group naming the framework
    // or a watched property refuses the import it holds as one the gate
    // does not read, as the import's own condition would.
    [Theory]
    [InlineData("'$(TargetFramework)' == 'net10.0'")]
    [InlineData("'$(CustomAfterMicrosoftCommonTargets)' == 'x'")]
    public async Task An_ImportGroup_condition_that_names_the_framework_or_a_watched_property_refuses_the_importAsync(string condition)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(InGroup(condition, Import("src/x/x.targets")))),
            ("src/x/x.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal([NotRead], result.Problems);
    }

    // A group condition that names no watched property lets the import
    // be followed, as the import's own condition does.
    [Fact]
    public async Task An_ImportGroup_condition_that_names_no_watched_property_lets_the_import_be_followedAsync()
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(InGroup("'$(Prop)' == 'true'", Import("src/x/x.targets")))),
            ("src/x/x.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            ["src/a/a.csproj: 'src/x/x.targets' mentions TargetFramework, so it may set the target frameworks"],
            result.Problems);
    }

    // A plain group (no condition) changes nothing: the followed literal
    // import under it is judged as without the group.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_plain_ImportGroup_around_a_followed_import_changes_nothingAsync(bool innocent)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets("<ImportGroup>\n" + Import("src/x/x.targets") + "\n</ImportGroup>")),
            ("src/x/x.targets", innocent ? "<Project>\n</Project>\n" : Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        if (innocent)
        {
            Assert.Empty(result.Problems);
            Assert.Equal(["src/a/a.csproj"], Paths(result));
        }
        else
        {
            Assert.Empty(result.Projects);
            Assert.Equal(
                ["src/a/a.csproj: 'src/x/x.targets' mentions TargetFramework, so it may set the target frameworks"],
                result.Problems);
        }
    }

    // A group of exactly `Exists('<the same path>')` is followed by the
    // walk's wide admission, which follows an import to judge its content
    // (so the walk over-refuses where the lookup is exact): clean when the
    // content is, refused by the content when it is not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_ImportGroup_of_Exists_of_the_same_path_is_followed_by_the_wide_admission_to_judge_contentAsync(bool innocent)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(InGroup("Exists('src/x/x.targets')", Import("src/x/x.targets")))),
            ("src/x/x.targets", innocent ? "<Project>\n</Project>\n" : Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        if (innocent)
        {
            Assert.Empty(result.Problems);
            Assert.Equal(["src/a/a.csproj"], Paths(result));
        }
        else
        {
            Assert.Empty(result.Projects);
            Assert.Equal(
                ["src/a/a.csproj: 'src/x/x.targets' mentions TargetFramework, so it may set the target frameworks"],
                result.Problems);
        }
    }

    // The group's condition folds into the import: a group and an own text
    // together are a conjunction that is never provable, an own
    // `Exists('<the same path>')` and a group that is itself that `Exists`
    // included, so after the plain definition the lookup cannot splice the
    // import, it may redefine the name, and the entry refuses.
    [Theory]
    [InlineData("'$(Configuration)' == 'x'", "Exists('redef.props')")]
    [InlineData("Exists('redef.props')", "Exists('redef.props')")]
    [InlineData("true", "Exists('redef.props')")]
    public async Task A_group_condition_unproves_an_own_Exists_of_the_same_path_in_the_lookupAsync(string group, string own)
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup><OtherProject>../b/b.csproj</OtherProject></PropertyGroup>",
            InGroup(group, Import("redef.props", own)),
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/redef.props", Props("OtherProject", Redefinition)),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        AssertWriteVerdict(result, clean: false, at: "src/a/Directory.Build.targets:7");
    }

    // At the walk, in an evaluated file where nothing else refuses first:
    // the import under a group + own condition is judged by BOTH texts,
    // each part alone. Two innocent texts let the import be followed (the
    // content then decides); either part naming the framework or a watched
    // property refuses the import, whichever side it sits on.
    [Theory]
    [InlineData("'$(Prop)' == 'true'", "'$(Other)' == 'x'", false)]
    [InlineData("'$(Prop)' == 'true'", "'$(TargetFramework)' == 'x'", true)]
    [InlineData("'$(TargetFramework)' == 'net10.0'", "'$(Other)' == 'x'", true)]
    [InlineData("'$(Prop)' == 'true'", "'$(CustomAfterMicrosoftCommonTargets)' == 'x'", true)]
    [InlineData("'$(CustomAfterMicrosoftCommonTargets)' == 'x'", "Exists('src/x/x.targets')", true)]
    [InlineData("'$(TargetFramework)' == 'net10.0'", "Exists('src/x/x.targets')", true)]
    public async Task A_group_condition_and_the_own_text_on_an_import_are_both_judgedAsync(string group, string own, bool refusedUnread)
    {
        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Targets(InGroup(group, Import("src/x/x.targets", own)))),
            ("src/x/x.targets", Declaration()),
            ("src/a/a.csproj", Tf("net10.0")));

        Assert.Empty(result.Projects);
        Assert.Equal(
            [
                refusedUnread
                    ? "src/a/a.csproj: the Import at Directory.Build.targets:3 imports a file the gate does not read"
                    : "src/a/a.csproj: 'src/x/x.targets' mentions TargetFramework, so it may set the target frameworks",
            ],
            result.Problems);
    }

    // The project side: the project's own body holds an import under a
    // group + own condition, ahead of the plain definition (so a followed
    // import is dead and the entry is clean). Only the import's OWN text
    // decides whether it is followed: both texts are judged, so two innocent
    // texts let the import be followed and the lookup answers (never opened
    // ahead of the definition); a part naming a watched property, the
    // group's or the import's own, leaves it unread and the lookup refuses.
    [Theory]
    [InlineData("'$(Configuration)' == 'x'", "'$(Other)' == 'y'", true)]
    [InlineData("'$(CustomAfterMicrosoftCommonTargets)' == 'x'", "'$(Other)' == 'y'", false)]
    [InlineData("'$(Configuration)' == 'x'", "'$(CustomAfterMicrosoftCommonTargets)' == 'y'", false)]
    public async Task A_group_condition_and_the_own_text_in_the_projects_body_are_both_judged_in_the_lookupAsync(string group, string own, bool clean)
    {
        string project = Lines(
            "<Project>",
            InGroup(group, Import("redef.props", own)),
            "<PropertyGroup><OtherProject>../b/b.csproj</OtherProject><TargetFramework>net10.0</TargetFramework></PropertyGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", InTarget(Write("$(OtherProject)", "net8.0"))),
            ("src/a/redef.props", Props("OtherProject", Redefinition)),
            ("src/a/a.csproj", project),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        if (clean)
        {
            Assert.Empty(result.Problems);
            Assert.Contains("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
            Assert.Contains(
                $"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}",
                result.Problems,
                StringComparer.Ordinal);
        }
    }

    // The contrast: an import's OWN condition of exactly
    // `Exists('<the same path>')` is the provable plain shape when it is the
    // fold's only part (an unconditioned group adds none) — followed, and
    // its redefinition overrides the plain definition, clean where the
    // content is.
    [Fact]
    public async Task An_Exists_same_path_own_condition_under_an_unconditioned_ImportGroup_stays_provableAsync()
    {
        string targets = Lines(
            "<Project>",
            "<PropertyGroup><OtherProject>../b/b.csproj</OtherProject></PropertyGroup>",
            "<ImportGroup>",
            Import("redef.props", "Exists('redef.props')"),
            "</ImportGroup>",
            "<Target Name=\"T\">",
            Write("$(OtherProject)", "net8.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/a/Directory.Build.targets", targets),
            ("src/a/redef.props", Props("OtherProject", Redefinition)),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net8.0")));

        Assert.Empty(result.Problems);
        Assert.Contains("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
    }

    // The chain idiom inside a conditioned group is a conditioned import,
    // no idiom: the project's file refuses the name lookup.
    [Fact]
    public async Task A_chain_idiom_inside_a_conditioned_ImportGroup_in_the_projects_file_refuses_the_name_lookupAsync()
    {
        string project = Lines(
            "<Project>",
            InGroup("true", PropsChainIdiom),
            "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("src/Directory.Build.props", Props("Victim", "../b/b.csproj")),
            ("src/a/Directory.Build.targets", InTarget(Write("$(Victim)", "net8.0"))),
            ("src/a/a.csproj", project),
            ("src/b/b.csproj", Tf("net8.0")));

        Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
        Assert.Contains(
            $"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 {CrossWriteTail}",
            result.Problems,
            StringComparer.Ordinal);
    }

    // ...and in an evaluated file the group's condition folds into the
    // idiom as well: it is not the idiom again, so it is not followed and
    // the root's definition (c, net10.0) is never read - the write, which
    // would be clean under it, refuses - and so does the conditioned chain
    // import itself, as one the gate does not read.
    [Fact]
    public async Task A_chain_idiom_inside_a_conditioned_ImportGroup_in_the_targets_is_no_longer_followedAsync()
    {
        string nearest = Lines(
            "<Project>",
            "<PropertyGroup><Victim>../b/b.csproj</Victim></PropertyGroup>",
            InGroup("true", TargetsChainIdiom),
            "<Target Name=\"T\">",
            Write("$(Victim)", "net10.0"),
            "</Target>",
            "</Project>");

        HeadProjectsResult result = await ReadAsync(
            ("Directory.Build.targets", Props("Victim", "../c/c.csproj")),
            ("src/a/Directory.Build.targets", nearest),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net8.0")),
            ("src/c/c.csproj", Tf("net10.0")));

        Assert.DoesNotContain("src/a/a.csproj", Paths(result), StringComparer.Ordinal);
        Assert.Equal(
            [
                "src/a/a.csproj: the Import at src/a/Directory.Build.targets:4 imports a file the gate does not read",
                $"src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:7 {CrossWriteTail}",
            ],
            result.Problems);
    }
}
