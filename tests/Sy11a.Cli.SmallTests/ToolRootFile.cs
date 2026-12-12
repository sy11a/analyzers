using System.Text;
using System.Text.RegularExpressions;

namespace Sy11a.Cli.SmallTests;

/// <summary>
/// What a tool's own root file declares: the texts it gives the shared
/// command set or the shared root shape, and the options it keeps for
/// itself.
///
/// The tools grant their internals to their own test projects, not to this
/// one, so their root file (src/&lt;tool&gt;/Cli/CliRoot.cs) is where the
/// declarations are read from (a subcommand's name from the command file
/// its root file names). The shape is then built in this process with the
/// texts the file declares, so the shape that is asserted is the shape the
/// tool shows; no command line runs.
/// </summary>
internal static partial class ToolRootFile
{
    // The members the shared set requires of a tool's root file, by the
    // names the CliCommandSetText initializer carries.
    private static readonly string[] _setMembers =
    [
        "RootDescription",
        "CheckDescription",
        "FullDescription",
        "AffectedDescription",
        "BaseDescription",
        "OutputDescription",
        "TargetName",
        "TargetDescription",
    ];

    // The members of the CliCommandSetText initializer: a name and a string.
    [GeneratedRegex(@"(?<name>[A-Za-z][A-Za-z0-9]*)\s*=\s*""(?<value>(?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SetTextMember { get; }

    // The options a tool declares for itself: the option and the body that
    // carries its description.
    // The name is either the literal or a constant of the file that holds it.
    [GeneratedRegex(@"new\((?:""(?<name>--[a-z0-9-]+)""|(?<constant>[A-Za-z][A-Za-z0-9]*))(?:,\s*""[^""]*"")?\)\s*\{(?<body>[^}]*)\}", RegexOptions.CultureInvariant | RegexOptions.Singleline, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OwnOption { get; }

    // A string constant of the file whose value is an option name.
    [GeneratedRegex(@"const\s+string\s+(?<constant>[A-Za-z][A-Za-z0-9]*)\s*=\s*""(?<name>--[a-z0-9-]+)""", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OptionNameConstant { get; }

    // The description inside such a body.
    [GeneratedRegex(@"Description\s*=\s*""(?<value>(?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OwnOptionDescription { get; }

    // The description the tool's root file gives the shared root shape:
    // the text its CliRootShape.Build call opens with.
    [GeneratedRegex(@"CliRootShape\.Build\(\s*""(?<value>(?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex RootShapeText { get; }

    // The builders whose commands the root file adds: every
    // <builder>Command.Build the CliRootShape.Build call names.
    [GeneratedRegex(@"(?<builder>[A-Za-z][A-Za-z0-9]*)Command\.Build", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SubcommandBuilder { get; }

    // One command file's declared command: a new("name" or a
    // new Command("name" declaration. An option's name starts with --, so
    // only command names match.
    [GeneratedRegex(@"new(?:\s+Command)?\(""(?<name>[a-z][a-z0-9-]*)""", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DeclaredCommand { get; }

    /// <summary>
    /// The tool's root file: the source it declares its command set in.
    /// </summary>
    /// <param name="project">The tool's project name, for example Sy11a.Lint.</param>
    /// <returns>The text of the tool's root file.</returns>
    public static string Read(string project)
        => File.ReadAllText(Path.Combine(Sy11a.Lint.Tests.RepositoryRoot.Find(), "src", project, "Cli", "CliRoot.cs"));

    /// <summary>
    /// The texts the tool gives the shared command set, as its root file
    /// declares them.
    /// </summary>
    /// <param name="project">The tool's project name, for example Sy11a.Lint.</param>
    /// <returns>The texts the tool passes to the shared builder.</returns>
    public static CliCommandSetText SharedTexts(string project)
    {
        string source = Read(project);
        int start = source.IndexOf("new CliCommandSetText", StringComparison.Ordinal);
        if (start < 0)
        {
            throw new InvalidOperationException($"{project} does not build its command set from Sy11a.Cli.");
        }

        int end = source.IndexOf("});", start, StringComparison.Ordinal);
        if (end < 0)
        {
            throw new InvalidOperationException($"{project} does not close the CliCommandSetText initializer.");
        }

        Dictionary<string, string> values = SetTextMember.Matches(source[start..end])
            .Cast<Match>()
            .ToDictionary(static match => match.Groups["name"].Value, static match => Unescape(match.Groups["value"].Value), StringComparer.Ordinal);

        // Every member the shared set requires is declared (ToDictionary has
        // already thrown on a second declaration of one); a missing one names
        // the tool and the member.
        foreach (string name in _setMembers)
        {
            _ = Member(values, project, name);
        }

        return new CliCommandSetText
        {
            RootDescription = values["RootDescription"],
            CheckDescription = values["CheckDescription"],
            FullDescription = values["FullDescription"],
            AffectedDescription = values["AffectedDescription"],
            BaseDescription = values["BaseDescription"],
            OutputDescription = values["OutputDescription"],
            TargetName = values["TargetName"],
            TargetDescription = values["TargetDescription"],
        };
    }

    /// <summary>
    /// The options the tool keeps for itself: the name and the description
    /// its root file declares.
    /// </summary>
    /// <param name="project">The tool's project name, for example Sy11a.Lint.</param>
    /// <returns>The tool's own options, in the order the file declares them.</returns>
    public static IReadOnlyList<(string Name, string Description)> OwnOptions(string project)
    {
        string source = Read(project);
        Dictionary<string, string> constants = OptionNameConstant.Matches(source)
            .Cast<Match>()
            .ToDictionary(static match => match.Groups["constant"].Value, static match => match.Groups["name"].Value, StringComparer.Ordinal);
        List<(string Name, string Description)> options = [];
        foreach (Match match in OwnOption.Matches(source))
        {
            Match description = OwnOptionDescription.Match(match.Groups["body"].Value);
            string constant = match.Groups["constant"].Value;
            if (description.Success && (match.Groups["name"].Success || constants.ContainsKey(constant)))
            {
                string name = match.Groups["name"].Success ? match.Groups["name"].Value : constants[constant];
                options.Add((name, Unescape(description.Groups["value"].Value)));
            }
        }

        return options;
    }

    /// <summary>
    /// The description the tool's root file gives the shared root shape:
    /// the text its CliRootShape.Build call opens with.
    /// </summary>
    /// <param name="project">The tool's project name, for example Sy11a.Git.</param>
    /// <returns>The description the tool's root shows.</returns>
    public static string RootDescription(string project)
    {
        Match match = RootShapeText.Match(Read(project));
        return match.Success
            ? Unescape(match.Groups["value"].Value)
            : throw new InvalidOperationException($"{project} does not build its root from CliRootShape.");
    }

    /// <summary>
    /// The names of the subcommands the tool's root file adds to the shared
    /// root shape: the command each builder it names declares in its own
    /// file, in the order the root file adds them.
    /// </summary>
    /// <param name="project">The tool's project name, for example Sy11a.Deps.</param>
    /// <returns>The subcommand names the root carries.</returns>
    public static IReadOnlyList<string> SubcommandNames(string project)
    {
        List<string> names = [];
        foreach (Match match in SubcommandBuilder.Matches(Read(project)))
        {
            string builder = match.Groups["builder"].Value;
            string file = Path.Combine(Sy11a.Lint.Tests.RepositoryRoot.Find(), "src", project, "Cli", $"{builder}Command.cs");
            names.Add(CommandName(project, builder, File.ReadAllText(file)));
        }

        return names;
    }

    // One text of the shared set, as the tool's root file declares it.
    private static string Member(Dictionary<string, string> values, string project, string name)
    {
        return values.TryGetValue(name, out string? value)
            ? value
            : throw new InvalidOperationException($"{project} does not declare {name} for the shared command set.");
    }

    // The command one builder declares: the last command its file news up —
    // the one the builder returns, after any command nested in it.
    private static string CommandName(string project, string builder, string source)
    {
        string? name = null;
        foreach (Match match in DeclaredCommand.Matches(source))
        {
            name = match.Groups["name"].Value;
        }

        return name ?? throw new InvalidOperationException($"{project}'s {builder}Command declares no command.");
    }

    // The C# string literal the file holds, without its escapes.
    private static string Unescape(string value)
    {
        if (!value.Contains('\\', StringComparison.Ordinal))
        {
            return value;
        }

        StringBuilder builder = new(value.Length);
        for (int index = 0; index < value.Length; index++)
        {
            if (value[index] != '\\' || index + 1 >= value.Length)
            {
                builder.Append(value[index]);
                continue;
            }

            index++;
            builder.Append(value[index] switch
            {
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                _ => value[index],
            });
        }

        return builder.ToString();
    }
}
