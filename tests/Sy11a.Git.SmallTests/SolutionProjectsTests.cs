using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The projects a solution lists (0010 R-066) and the solution a fix names, called without the rule: the two formats, the
/// normalised paths, the solution folders of a <c>.sln</c>, the character cap and the target choice.
/// </summary>
public sealed class SolutionProjectsTests
{
    private const int Cap = 4 * 1024 * 1024;

    private const string Header = "Microsoft Visual Studio Solution File, Format Version 12.00\r\n";

    private static string SlnLine(string type, string name, string path)
        => "Project(\"{" + type + "}\") = \"" + name + "\", \"" + path + "\", \"{22222222-2222-2222-2222-222222222222}\"\r\nEndProject\r\n";

    private static string Padded(string text, int length, string close)
        => text + new string(' ', length - text.Length - close.Length) + close;

    [Fact]
    public void A_slnx_lists_its_project_paths_at_any_depth_relative_to_its_directory()
    {
        const string Text = "<Solution>\n  <Project Path=\"A/A.csproj\" />\n  <Folder Name=\"/t/\">\n"
            + "    <Project Path=\"..\\lib\\B\\B.csproj\" />\n  </Folder>\n  <Project Path=\"\" />\n</Solution>\n";

        IReadOnlyList<string> projects = SolutionProjects.Parse("sub/S.slnx", Text);

        Assert.Equal<string>(["sub/A/A.csproj", "lib/B/B.csproj"], projects, StringComparer.Ordinal);
    }

    [Fact]
    public void An_sln_lists_its_projects_and_skips_a_solution_folder()
    {
        string text = Header
            + SlnLine("2150E333-8FDC-42A3-9474-1A3956D46DE8", "src", "src")
            + SlnLine("FAE04EC0-301F-11D3-BF4B-00C04F79EFBC", "A", ".\\src\\A\\A.csproj")
            + SlnLine("F2A71F9B-5D33-465A-A702-920D77279786", "F", "src\\F\\F.fsproj");

        IReadOnlyList<string> projects = SolutionProjects.Parse("App.sln", text);

        Assert.Equal<string>(["src/A/A.csproj", "src/F/F.fsproj"], projects, StringComparer.Ordinal);
    }

    [Fact]
    public void A_path_that_leaves_the_repository_root_is_dropped()
        => Assert.Empty(SolutionProjects.Parse("a/S.slnx", "<Solution><Project Path=\"../../x/X.csproj\" /></Solution>"));

    [Fact]
    public void A_slnx_of_exactly_the_cap_parses()
    {
        string text = Padded("<Solution><Project Path=\"A/A.csproj\" />", Cap, "</Solution>");

        Assert.Equal(Cap, text.Length);
        Assert.Equal<string>(["A/A.csproj"], SolutionProjects.Parse("S.slnx", text), StringComparer.Ordinal);
    }

    [Fact]
    public void An_sln_of_exactly_the_cap_parses()
    {
        string text = Padded(Header + SlnLine("FAE04EC0-301F-11D3-BF4B-00C04F79EFBC", "A", "A\\A.csproj"), Cap, "\r\n");

        Assert.Equal(Cap, text.Length);
        Assert.Equal<string>(["A/A.csproj"], SolutionProjects.Parse("S.sln", text), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("S.slnx")]
    [InlineData("S.sln")]
    public void A_solution_one_character_over_the_cap_is_refused_before_it_is_parsed(string path)
    {
        string text = new('x', Cap + 1);

        FormatException error = Assert.Throws<FormatException>(() => SolutionProjects.Parse(path, text));

        Assert.Equal("the solution is larger than 4194304 characters", error.Message);
    }

    [Fact]
    public void A_dtd_in_a_slnx_is_a_format_exception()
    {
        const string Text = "<!DOCTYPE Solution [<!ENTITY e \"src/A/A.csproj\">]><Solution><Project Path=\"a.csproj\">&e;</Project></Solution>";

        FormatException error = Assert.Throws<FormatException>(() => SolutionProjects.Parse("S.slnx", Text));

        Assert.StartsWith("the solution does not parse: ", error.Message, StringComparison.Ordinal);
        Assert.Contains("DTD is prohibited", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_target_is_the_deepest_solution_whose_directory_holds_the_project()
        => Assert.Equal("src/Lib/Lib.slnx", SolutionProjects.TargetFor("src/Lib/New/New.csproj", ["All.slnx", "src/Lib/Lib.slnx", "src/S.slnx"]));

    [Fact]
    public void The_containing_solution_is_found_whatever_the_letter_case_of_its_directory()
        => Assert.Equal("src/Lib/Lib.slnx", SolutionProjects.TargetFor("SRC/lib/New/New.csproj", ["All.slnx", "src/Lib/Lib.slnx"]));

    [Fact]
    public void A_solution_in_a_sibling_directory_with_a_shared_prefix_does_not_hold_the_project()
        => Assert.Equal("All.slnx", SolutionProjects.TargetFor("src/LibMore/New.csproj", ["src/Lib/Lib.slnx", "All.slnx"]));

    [Fact]
    public void Without_a_containing_solution_the_first_root_solution_is_the_target()
        => Assert.Equal("Root.sln", SolutionProjects.TargetFor("b/New.csproj", ["a/A.slnx", "Root.sln", "Second.slnx"]));

    [Fact]
    public void Without_a_containing_or_root_solution_the_first_solution_is_the_target()
        => Assert.Equal("a/A.slnx", SolutionProjects.TargetFor("b/New.csproj", ["a/A.slnx", "c/C.slnx"]));

    [Fact]
    public void Without_a_solution_there_is_no_target()
        => Assert.Null(SolutionProjects.TargetFor("b/New.csproj", []));
}
