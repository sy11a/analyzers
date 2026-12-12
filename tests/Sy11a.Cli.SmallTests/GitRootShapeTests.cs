using System.CommandLine;

namespace Sy11a.Cli.SmallTests;

/// <summary>
/// The shape of the sy11a-git root after the fold onto the shared root
/// shape (case 0012, R-002): the root keeps its description, its one check
/// command and the default --help action, and the check command keeps the
/// options the tool's root file (src/Sy11a.Git/Cli/CliRoot.cs) declares,
/// with today's names and descriptions. The git root is the tool's own
/// arrangement, not the shared command set, so the shape is built here from
/// the file's declarations and every assertion parses in this process; no
/// command line runs.
/// </summary>
public sealed class GitRootShapeTests
{
    private const string Project = "Sy11a.Git";

    /// <summary>
    /// The description the git root gives the shared root shape today
    /// (src/Sy11a.Git/Cli/CliRoot.cs).
    /// </summary>
    private const string RootDescriptionText = "sy11a-git: branch, commit and pull-request gate";

    /// <summary>
    /// The options the git root declares for its check command, with the
    /// descriptions it gives them today (the pull-request option's name is
    /// --pr).
    /// </summary>
    private static readonly IReadOnlyList<OwnOptionText> _checkOptions =
    [
        new("--base", "Git ref the head is compared against (default: the default branch's remote ref)"),
        new("--head", "Git ref of the head side (default: HEAD)"),
        new("--branch", "Name of the branch under check (default: the current branch)"),
        new("--title", "Title of the planned pull request (cannot be combined with --pr)"),
        new("--body-file", "Path of the file with the planned pull request body (cannot be combined with --pr)"),
        new("--pr", "Number of the pull request; its title, body, base and state are read with gh"),
        new("--point", "Point of the run's life: pre-push, pre-create, local-ci or merge (default: local-ci)"),
        new("--output", "Path of the SARIF report"),
    ];

    // One value per option of the binding fact below: the name each
    // argument spells and the value the parse must bind to it.
    private static readonly Dictionary<string, string> _boundValues = new(StringComparer.Ordinal)
    {
        ["--base"] = "origin/main",
        ["--head"] = "feature-head",
        ["--branch"] = "feat/git-gate",
        ["--title"] = "Add the gate",
        ["--body-file"] = "pull-request-body.md",
        ["--pr"] = "7",
        ["--point"] = "pre-push",
        ["--output"] = "out.sarif",
    };

    [Fact]
    public void The_check_command_keeps_its_options_with_today_s_names_and_descriptions()
    {
        IReadOnlyList<(string Name, string Description)> declared = ToolRootFile.OwnOptions(Project);

        Assert.Equal(
            _checkOptions.Select(static option => option.Name).Order(StringComparer.Ordinal),
            declared.Select(static option => option.Name).Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        foreach (OwnOptionText expected in _checkOptions)
        {
            Assert.Contains(declared, own => own.Name == expected.Name && own.Description == expected.Description);
        }
    }

    [Fact]
    public async Task The_root_keeps_its_description_its_check_command_and_the_default_help_actionAsync()
    {
        DeclaredRoot root = TheDeclaredRoot();

        Assert.Equal(RootDescriptionText, root.Root.Description);
        Assert.Same(root.Check, Assert.Single(root.Root.Subcommands));
        Assert.NotNull(root.Root.Action);

        await RootShapeParse.ShowsTheRootHelpAsync(root.Root, RootDescriptionText, ["check"]);

        // Without a command the root runs its own action: the default help.
        RootShapeParse.WithoutACommandTheRootParsesToItsOwnAction(root.Root);
    }

    [Fact]
    public void The_check_command_binds_the_options_it_declares()
    {
        DeclaredRoot root = TheDeclaredRoot();
        string[] arguments = ["check", .. _boundValues.SelectMany(static pair => (IEnumerable<string>)[pair.Key, pair.Value])];
        ParseResult parsed = root.Root.Parse(arguments);

        Assert.Empty(parsed.Errors);
        foreach (KeyValuePair<string, string> pair in _boundValues)
        {
            Assert.Equal(pair.Value, parsed.GetValue(OptionOf(root.Check, pair.Key)));
        }
    }

    [Fact]
    public void The_check_command_s_options_default_to_nothing()
    {
        DeclaredRoot root = TheDeclaredRoot();
        ParseResult parsed = root.Root.Parse(["check"]);

        Assert.Empty(parsed.Errors);
        foreach (Option option in root.Check.Options)
        {
            Assert.Null(parsed.GetValue(OptionOf(root.Check, option.Name)));
        }
    }

    /// <summary>
    /// The git root, rebuilt in this process with the declarations the
    /// tool's root file makes: the description it gives the shared root
    /// shape and the options it declares for its check command. The alias
    /// the file gives --output is no declaration the harness reads, so the
    /// shape here carries the names and the descriptions only.
    /// </summary>
    private static DeclaredRoot TheDeclaredRoot()
    {
        Command check = new("check");
        foreach ((string name, string description) in ToolRootFile.OwnOptions(Project))
        {
            check.Add(new Option<string?>(name) { Description = description });
        }

        return new(CliRootShape.Build(ToolRootFile.RootDescription(Project), check), check);
    }

    // The option the check command carries under the given name: the
    // arrangement of the parse facts, kept beside them.
    private static Option<string?> OptionOf(Command check, string name)
        => (Option<string?>)check.Options.Single(option => option.Name == name);

    // The root and its check command, as the declarations build them: what
    // the facts assert on.
    private sealed record DeclaredRoot(RootCommand Root, Command Check);
}
