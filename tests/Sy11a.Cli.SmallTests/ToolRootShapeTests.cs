using System.CommandLine;

namespace Sy11a.Cli.SmallTests;

/// <summary>
/// The shape a tool's root keeps after the fold onto the shared command set
/// (case 0012, R-002/R-003): the check command's shared options and the
/// target argument keep the names, the descriptions, the defaults and the
/// arities the tool gives them, the root keeps its description and the
/// default --help action, and the options the tool has on its own stay in
/// the tool.
///
/// The facts are the shared arrangement, written once; each derived file
/// pins ITS root's texts (the project, the <c>CliCommandSetText</c> its
/// root file declares and the options the tool keeps), so the same shape is
/// asserted against every tool's own declarations. Every assertion parses
/// in this process; no command line runs.
/// </summary>
public abstract class ToolRootShapeTests
{
    /// <summary>
    /// The tool's project name, for example Sy11a.Lint: where its root file
    /// is read from.
    /// </summary>
    protected abstract string Project { get; }

    /// <summary>
    /// The texts the tool's root file gives the shared command set.
    /// </summary>
    protected abstract CliCommandSetText Texts { get; }

    /// <summary>
    /// The options the tool keeps for itself, with their descriptions.
    /// </summary>
    internal abstract IReadOnlyList<OwnOptionText> OwnOptions { get; }

    // The shared set built with the tool's own declarations.
    private CliCommandSet Set => CliCommandSet.Build(ToolRootFile.SharedTexts(Project));

    [Fact]
    public void The_root_keeps_the_shared_options_it_had_before_the_fold()
    {
        CliCommandSet set = Set;

        (string LongName, Option Shared)[] sharedOptions =
        [
            ("--full", set.Check.Full),
            ("--affected", set.Check.Affected),
            ("--base", set.Check.BaseRef),
            ("--output", set.Check.Output),
        ];
        foreach ((string longName, Option sharedOption) in sharedOptions)
        {
            Assert.Same(sharedOption, OptionNamed(set, longName));
        }

        Assert.Equal(
            (Texts.FullDescription, Texts.AffectedDescription, Texts.BaseDescription, Texts.OutputDescription),
            (set.Check.Full.Description, set.Check.Affected.Description, set.Check.BaseRef.Description, set.Check.Output.Description));
        Assert.Contains("-o", set.Check.Output.Aliases, StringComparer.Ordinal);
    }

    [Fact]
    public void The_root_keeps_the_arity_and_the_default_of_the_shared_options()
    {
        CliCommandSet set = Set;

        (Option Shared, ArgumentArity Expected)[] arities =
        [
            (set.Check.Full, ArgumentArity.ZeroOrOne),
            (set.Check.Affected, ArgumentArity.ZeroOrOne),
            (set.Check.BaseRef, ArgumentArity.ExactlyOne),
            (set.Check.Output, ArgumentArity.ExactlyOne),
        ];
        foreach ((Option option, ArgumentArity arity) in arities)
        {
            Assert.Equal(arity, option.Arity);
        }

        CliShapeParse.DefaultsTheSharedOptions(set);
    }

    [Fact]
    public void The_root_keeps_the_target_argument_it_had_before_the_fold()
    {
        CliCommandSet set = Set;

        Assert.Same(set.Check.Target, Assert.Single(set.Check.Command.Arguments));
        Assert.Equal(
            (Texts.TargetName, Texts.TargetDescription),
            (set.Check.Target.Name, set.Check.Target.Description));
        Assert.Equal(ArgumentArity.ZeroOrOne, set.Check.Target.Arity);
    }

    [Fact]
    public async Task The_root_keeps_its_description_and_the_default_help_actionAsync()
    {
        CliCommandSet set = Set;

        Assert.Equal(Texts.RootDescription, set.Root.Description);
        Assert.Equal(Texts.CheckDescription, set.Check.Command.Description);
        Assert.NotNull(set.Root.Action);
        Assert.Null(set.Check.Command.Action);

        // The shared command set carries the one command "check".
        await RootShapeParse.ShowsTheRootHelpAsync(set.Root, Texts.RootDescription, ["check"]);

        // Without a command the root runs its own action: the default help.
        CliShapeParse.WithoutACommandTheRootParsesToItsOwnAction(set);
    }

    [Fact]
    public void The_parse_binds_the_shared_options_and_the_target()
        => CliShapeParse.BindsTheSharedOptionsAndTheTarget(Set);

    [Fact]
    public void The_root_keeps_its_own_options_in_the_tool()
    {
        CliCommandSet set = Set;

        // The shared set carries the shared options only: the options the
        // tool has on its own stay in the tool.
        Assert.Equal(
            ["--affected", "--base", "--full", "--output"],
            set.Check.Command.Options.Select(static option => option.Name).Order(StringComparer.Ordinal),
            StringComparer.Ordinal);

        IReadOnlyList<(string Name, string Description)> declared = ToolRootFile.OwnOptions(Project);
        foreach (OwnOptionText expected in OwnOptions)
        {
            Assert.Contains(declared, own => own.Name == expected.Name && own.Description == expected.Description);
        }
    }

    // The shared option the check command carries under the given name: the
    // arrangement of the Same assertions above, kept beside them.
    private static Option OptionNamed(CliCommandSet set, string name)
        => set.Check.Command.Options.Single(option => option.Name == name);
}
