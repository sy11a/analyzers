using System.CommandLine;

namespace Sy11a.Cli.SmallTests;

/// <summary>
/// The shape of the shared command set (case 0012, R-003): the root command
/// with the tool's description and the default help action, and the check
/// command with the shared options (--full, --affected, --base, --output)
/// and the positional argument. The texts are the ones the Arch root gives
/// the set today (R-006: the fold keeps the names, the descriptions and the
/// arities). Every assertion parses in this process; no command line runs.
/// </summary>
public sealed class CliShapeTests
{
    /// <summary>
    /// The texts the Arch root gives the shared set today
    /// (src/Sy11a.Arch/Cli/CliRoot.cs).
    /// </summary>
    private static readonly CliCommandSetText _archText = new()
    {
        RootDescription = "sy11a-arch: architecture gate for the operator's .NET repositories",
        CheckDescription = "Load the solution and run the architecture checks (skeleton: no rules yet)",
        FullDescription = "Load the whole solution and run every check (default)",
        AffectedDescription = "Run only checks on projects affected by the working-tree changes (vs --base or origin/HEAD)",
        BaseDescription = "Git ref to diff against (with --affected or --changed); --affected defaults to origin/HEAD, --changed to gate.json's targetBranch",
        TargetName = "target",
        TargetDescription = "Solution/project file or directory; defaults to the current directory",
    };

    [Fact]
    public void Build_gives_the_root_the_tool_s_description_and_the_check_command_its_own()
    {
        CliCommandSet set = CliCommandSet.Build(_archText);

        Assert.Equal(_archText.RootDescription, set.Root.Description);
        Assert.Equal("check", set.Check.Command.Name);
        Assert.Equal(_archText.CheckDescription, set.Check.Command.Description);
        Assert.Same(set.Check.Command, Assert.Single(set.Root.Subcommands));
    }

    [Fact]
    public void The_root_command_is_named_after_the_executable_and_not_after_the_description()
    {
        CliCommandSet set = CliCommandSet.Build(_archText);

        Assert.NotEqual(_archText.RootDescription, set.Root.Name, StringComparer.Ordinal);
        Assert.DoesNotContain(Path.DirectorySeparatorChar.ToString(), set.Root.Name, StringComparison.Ordinal);
    }

    [Fact]
    public void The_shared_set_gives_the_root_its_help_action_and_leaves_the_check_handler_to_the_tool()
    {
        CliCommandSet set = CliCommandSet.Build(_archText);

        Assert.NotNull(set.Root.Action);
        Assert.Null(set.Check.Command.Action);
    }

    [Fact]
    public async Task Without_a_command_invoking_the_root_shows_the_tool_s_help_and_exits_zeroAsync()
    {
        CliCommandSet set = CliCommandSet.Build(_archText);
        await using StringWriter writer = new();
        TextWriter originalOut = Console.Out;
        Console.SetOut(writer);
        try
        {
            int exitCode = await set.Root.Parse([]).InvokeAsync(new InvocationConfiguration { Output = writer }, TestContext.Current.CancellationToken);

            Assert.Equal(0, exitCode);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        string help = writer.ToString();
        Assert.Contains(_archText.RootDescription, help, StringComparison.Ordinal);
    }

    [Fact]
    public void The_check_command_carries_the_shared_options()
    {
        CliCommandSet set = CliCommandSet.Build(_archText);

        Assert.Same(set.Check.Full, set.Check.Command.Options.Single(static option => option.Name is "--full"));
        Assert.Same(set.Check.Affected, set.Check.Command.Options.Single(static option => option.Name is "--affected"));
        Assert.Same(set.Check.BaseRef, set.Check.Command.Options.Single(static option => option.Name is "--base"));
        Assert.Same(set.Check.Output, set.Check.Command.Options.Single(static option => option.Name is "--output"));
    }

    [Fact]
    public void The_check_command_carries_the_positional_argument()
    {
        CliCommandSet set = CliCommandSet.Build(_archText);

        Assert.Same(set.Check.Target, Assert.Single(set.Check.Command.Arguments));
    }

    [Fact]
    public void Every_shared_option_carries_the_description_the_tool_gives_it()
    {
        CliCommandSet set = CliCommandSet.Build(_archText);

        AssertDescription(_archText.FullDescription, set.Check.Full);
        AssertDescription(_archText.AffectedDescription, set.Check.Affected);
        AssertDescription(_archText.BaseDescription, set.Check.BaseRef);
    }

    [Fact]
    public void The_output_option_takes_the_shared_default_and_the_short_alias()
    {
        CliCommandSet set = CliCommandSet.Build(_archText);

        AssertDescription("Path of the SARIF report", set.Check.Output);
        Assert.Contains("-o", set.Check.Output.Aliases, StringComparer.Ordinal);
    }

    [Fact]
    public void A_tool_that_names_its_own_output_description_wins_over_the_shared_default()
    {
        CliCommandSet set = CliCommandSet.Build(_archText with { OutputDescription = "Path of the merged SARIF report" });

        AssertDescription("Path of the merged SARIF report", set.Check.Output);
    }

    [Fact]
    public void The_positional_argument_is_optional_and_named_by_the_tool()
    {
        CliCommandSet set = CliCommandSet.Build(_archText);

        AssertName(_archText.TargetName, set.Check.Target);
        AssertDescription(_archText.TargetDescription, set.Check.Target);
        Assert.Equal(ArgumentArity.ZeroOrOne, set.Check.Target.Arity);
    }

    [Fact]
    public void The_positional_argument_is_the_repo_root_the_tool_names()
    {
        CliCommandSet set = CliCommandSet.Build(_archText with { TargetName = "repo-root", TargetDescription = "Repository root to check; defaults to the current directory's git top level" });

        AssertName("repo-root", set.Check.Target);
        AssertDescription("Repository root to check; defaults to the current directory's git top level", set.Check.Target);
    }

    [Fact]
    public void The_parse_binds_the_shared_options_and_the_positional_argument()
    {
        CliCommandSet set = BuildWithTheToolHandler();

        CliShapeParse.BindsTheSharedOptionsAndTheTarget(set);
    }

    [Fact]
    public void The_parse_without_a_target_leaves_the_argument_null()
    {
        CliCommandSet set = BuildWithTheToolHandler();

        CliShapeParse.AffectedWithoutATarget(set);
    }

    [Fact]
    public void Without_a_command_the_root_parses_to_its_own_action()
    {
        CliCommandSet set = CliCommandSet.Build(_archText);

        CliShapeParse.WithoutACommandTheRootParsesToItsOwnAction(set);
    }

    [Fact]
    public async Task The_help_of_the_root_shows_the_tool_s_description_and_the_check_commandAsync()
    {
        CliCommandSet set = CliCommandSet.Build(_archText);

        (int exitCode, string help) = await RootShapeParse.RootHelpAsync(set.Root);

        Assert.Equal(0, exitCode);
        Assert.Contains(_archText.RootDescription, help, StringComparison.Ordinal);
        Assert.Contains("check", help, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_help_of_the_check_command_lists_the_shared_optionsAsync()
    {
        CliCommandSet set = BuildWithTheToolHandler();
        await using StringWriter writer = new();

        int exitCode = await set.Root.Parse(["check", "--help"]).InvokeAsync(new InvocationConfiguration { Output = writer }, TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
        string help = writer.ToString();
        Assert.All(["--full", "--affected", "--base", "--output"], option => Assert.Contains(option, help, StringComparison.Ordinal));
    }

    /// <summary>
    /// The shared set with the handler a tool wires into the check command
    /// (the shared builder leaves that to the tool).
    /// </summary>
    private static CliCommandSet BuildWithTheToolHandler()
    {
        CliCommandSet set = CliCommandSet.Build(_archText);
        set.Check.Command.SetAction(static _ => 0);
        return set;
    }

    /// <summary>
    /// The arrangement the shape facts share: the text the shared builder
    /// gives one of the check command's members. The option facts and the
    /// positional-argument fact assert through it, so the arrangement is
    /// written once and the texts stay pinned where the tool gives them.
    /// </summary>
    private static void AssertDescription(string expected, Symbol member)
        => Assert.Equal(expected, member.Description);

    /// <summary>
    /// The name the shared builder gives one of the check command's
    /// members: the arrangement of the text, kept beside it.
    /// </summary>
    private static void AssertName(string expected, Symbol member)
        => Assert.Equal(expected, member.Name);
}
