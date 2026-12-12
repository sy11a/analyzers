using Sy11a.Deps.Inputs;
using static Sy11a.Deps.SmallTests.TestText;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The projects a solution lists (0011 R-001, plan ruling "Which projects SYV0022 reads"): <c>.sln</c> lines and
/// <c>.slnx</c> elements resolved against the solution's directory, and every text the gate cannot read whole as one
/// problem with its exact message.
/// </summary>
public sealed class SolutionProjectsTests
{
    private const string Header = "Microsoft Visual Studio Solution File, Format Version 12.00";

    private const string CSharp = "{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}";

    private const string Folder = "{2150E333-8FDC-42A3-9474-1A3956D46DE8}";

    private static string Entry(string path, string type = CSharp)
        => $"Project(\"{type}\") = \"x\", \"{path}\", \"{{11111111-1111-1111-1111-111111111111}}\"";

    private static string Sln(params string[] entries)
        => Lines([Header, .. entries.SelectMany(entry => new[] { entry, "EndProject" }), "Global", "EndGlobal"]);

    private static string Slnx(params string[] elements) => Lines(["<Solution>", .. elements, "</Solution>"]);

    private static IReadOnlyList<string> Listed(string solutionPath, string text)
    {
        SolutionProjectsResult result = SolutionProjects.ListedIn(solutionPath, text);
        Assert.True(result.Problem is null, "refused: " + result.Problem);
        return result.Projects;
    }

    private static string Refused(string solutionPath, string text)
    {
        SolutionProjectsResult result = SolutionProjects.ListedIn(solutionPath, text);
        Assert.True(result.IsRefused, "listed: " + string.Join(',', result.Projects));
        Assert.Empty(result.Projects);
        return result.Problem!;
    }

    // ---- .sln

    [Fact]
    public void A_blank_solution_path_is_an_argument_error() =>
        _ = Assert.Throws<ArgumentException>(() => SolutionProjects.ListedIn(" ", Sln()));

    [Fact]
    public void A_sln_lists_its_projects_with_backslashes_folded_to_slashes()
    {
        string text = Sln(Entry(@"src\a\a.csproj"), Entry("lib/b.fsproj"), Entry("c.vbproj"));

        Assert.Equal(["src/a/a.csproj", "lib/b.fsproj", "c.vbproj"], Listed("app.sln", text));
    }

    [Fact]
    public void A_sln_entry_with_CRLF_line_ends_is_read()
    {
        string text = Sln(Entry(@"src\a\a.csproj")).Replace("\n", "\r\n", StringComparison.Ordinal);

        Assert.Equal(["src/a/a.csproj"], Listed("app.sln", text));
    }

    [Fact]
    public void A_sln_solution_folder_entry_has_no_project_extension_and_is_skipped()
    {
        string text = Sln(Entry("Solution Items", Folder), Entry(@"src\a\a.csproj"));

        Assert.Equal(["src/a/a.csproj"], Listed("app.sln", text));
    }

    [Fact]
    public void A_sln_entry_for_a_shared_project_with_another_extension_is_skipped() =>
        Assert.Empty(Listed("app.sln", Sln(Entry("shared.shproj"))));

    [Fact]
    public void Paths_resolve_against_the_solutions_own_directory_and_fold_dot_segments()
    {
        string text = Sln(Entry(@"..\lib\lib.csproj"), Entry(@".\x\\y.csproj"), Entry("sub/../z.csproj"));

        Assert.Equal(["lib/lib.csproj", "src/x/y.csproj", "src/z.csproj"], Listed("src/app.sln", text));
    }

    [Fact]
    public void The_extensions_of_the_solution_and_its_projects_match_ignoring_case() =>
        Assert.Equal(["A.CSPROJ"], Listed("APP.SLN", Sln(Entry("A.CSPROJ"))));

    [Fact]
    public void A_sln_without_the_header_is_not_a_visual_studio_solution() =>
        Assert.Equal("app.sln: not a Visual Studio solution", Refused("app.sln", "just text"));

    [Fact]
    public void A_sln_project_line_that_does_not_parse_is_a_problem_naming_the_line()
    {
        string text = Lines(Header, "Project(\"x\") = broken", "EndProject");

        Assert.Equal(
            "app.sln: a Project line that does not parse: Project(\"x\") = broken",
            Refused("app.sln", text));
    }

    [Theory]
    [InlineData(@"..\..\x\x.csproj")]
    [InlineData("/etc/x.csproj")]
    [InlineData(@"\\server\share\x.csproj")]
    [InlineData(@"C:\work\x.csproj")]
    public void A_sln_entry_that_leaves_the_repository_is_a_problem(string path)
    {
        Assert.Equal(
            $"src/app.sln: lists '{path}', which is not inside the repository",
            Refused("src/app.sln", Sln(Entry(path))));
    }

    [Fact]
    public void The_first_problem_of_a_solution_is_the_one_reported()
    {
        string text = Sln(Entry("/a.csproj"), Entry("/b.csproj"));

        Assert.Equal("app.sln: lists '/a.csproj', which is not inside the repository", Refused("app.sln", text));
    }

    [Fact]
    public void A_sln_text_over_a_million_characters_is_refused_by_size()
    {
        string text = Header + new string(' ', SafeXml.MaxTextLength);

        Assert.Equal("app.sln: larger than 1 million characters", Refused("app.sln", text));
    }

    [Fact]
    public void A_long_path_in_a_problem_is_cut_with_an_ellipsis()
    {
        string path = "/" + new string('a', 300) + ".csproj";

        string message = Refused("app.sln", Sln(Entry(path)));

        Assert.Equal($"app.sln: lists '{path[..79]}…', which is not inside the repository", message);
    }

    // ---- .slnx

    [Fact]
    public void A_slnx_lists_every_Project_path_nested_folders_included()
    {
        string text = Slnx(
            "<Folder Name=\"/src/\">",
            "<Project Path=\"src/a/a.csproj\" />",
            "<Folder Name=\"/deep/\"><Project Path=\"src\\b\\b.csproj\" /></Folder>",
            "</Folder>",
            "<Project Path=\"c.fsproj\" />");

        Assert.Equal(["src/a/a.csproj", "src/b/b.csproj", "c.fsproj"], Listed("app.slnx", text));
    }

    [Fact]
    public void A_slnx_lists_a_path_whatever_its_extension() =>
        Assert.Equal(["shared.shproj"], Listed("app.slnx", Slnx("<Project Path=\"shared.shproj\" />")));

    [Fact]
    public void A_slnx_resolves_against_the_solutions_directory()
    {
        string text = Slnx("<Project Path=\"../lib/lib.csproj\" />", "<Project Path=\"x/x.csproj\" />");

        Assert.Equal(["lib/lib.csproj", "src/x/x.csproj"], Listed("src/app.slnx", text));
    }

    [Fact]
    public void A_slnx_in_upper_case_is_read_as_a_slnx() =>
        Assert.Equal(["a.csproj"], Listed("APP.SLNX", Slnx("<Project Path=\"a.csproj\" />")));

    [Theory]
    [InlineData("<Project />")]
    [InlineData("<Project Path=\"\" />")]
    [InlineData("<Project Path=\" \" />")]
    public void A_slnx_Project_without_a_path_is_a_problem_and_not_a_skip(string element) =>
        Assert.Equal("app.slnx: a Project without a Path", Refused("app.slnx", Slnx(element)));

    [Fact]
    public void A_slnx_path_outside_the_repository_is_a_problem()
    {
        Assert.Equal(
            "app.slnx: lists '../../x.csproj', which is not inside the repository",
            Refused("app.slnx", Slnx("<Project Path=\"../../x.csproj\" />")));
    }

    [Fact]
    public void A_slnx_over_a_million_characters_is_refused_by_size_as_a_problem()
    {
        string text = "<Solution>" + new string(' ', SafeXml.MaxTextLength) + "</Solution>";

        Assert.Equal("app.slnx: larger than 1 million characters", Refused("app.slnx", text));
    }

    [Fact]
    public void A_slnx_with_a_DTD_throws_the_unreadable_exception_naming_the_solution()
    {
        TfmUnreadableException ex = Assert.Throws<TfmUnreadableException>(
            () => SolutionProjects.ListedIn("app.slnx", "<!DOCTYPE Solution><Solution/>"));

        Assert.Equal("app.slnx: a DTD is not read", ex.Message);
    }

    [Fact]
    public void A_malformed_slnx_throws_the_unreadable_exception()
    {
        TfmUnreadableException ex = Assert.Throws<TfmUnreadableException>(
            () => SolutionProjects.ListedIn("app.slnx", "<Solution><Project>"));

        Assert.StartsWith("app.slnx: not well-formed XML: ", ex.Message, StringComparison.Ordinal);
    }

    // ---- other files

    [Theory]
    [InlineData("app.slnf")]
    [InlineData("app.csproj")]
    [InlineData("app")]
    public void A_file_that_is_neither_a_sln_nor_a_slnx_is_not_read(string path) =>
        Assert.Equal($"{path}: not a .sln or .slnx solution", Refused(path, "{}"));
}
