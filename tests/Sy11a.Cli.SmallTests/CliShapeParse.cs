using System.CommandLine;

namespace Sy11a.Cli.SmallTests;

/// <summary>
/// The arrangement the shape files share (case 0012, R-003): whatever
/// texts a tool gives the shared command set, the check command parses
/// the shared options and the positional argument the same way, and the
/// root parses without a command to its own action (the root's help lives
/// in <see cref="RootShapeParse"/>). Each shape file keeps pinning its own
/// root's texts; the checks below hold what the shared builder guarantees,
/// written once. They assert through different shapes (a binding tuple, a
/// default tuple, a bare parse, a parse without a command), so they stay
/// separate cases and not one copy.
/// </summary>
internal static class CliShapeParse
{
    /// <summary>
    /// The check command binds the shared options and the positional
    /// argument: full on, affected off, the base ref, the output and the
    /// target read from the command line.
    /// </summary>
    /// <param name="set">The shared command set, built with a tool's texts.</param>
    public static void BindsTheSharedOptionsAndTheTarget(CliCommandSet set)
    {
        ParseResult parsed = set.Root.Parse(["check", "--full", "--base", "origin/main", "--output", "out.sarif", "/repo"]);

        Assert.Empty(parsed.Errors);
        Assert.Same(set.Check.Command, parsed.CommandResult.Command);
        Assert.True(parsed.GetValue(set.Check.Full));
        Assert.False(parsed.GetValue(set.Check.Affected));
        Assert.Equal(
            ("origin/main", "out.sarif", "/repo"),
            (parsed.GetValue(set.Check.BaseRef), parsed.GetValue(set.Check.Output), parsed.GetValue(set.Check.Target)));
    }

    /// <summary>
    /// Without flags the shared options keep their defaults: full and
    /// affected off, the base ref and the output null.
    /// </summary>
    /// <param name="set">The shared command set, built with a tool's texts.</param>
    public static void DefaultsTheSharedOptions(CliCommandSet set)
    {
        ParseResult parsed = set.Root.Parse(["check"]);

        Assert.Empty(parsed.Errors);
        Assert.Equal(
            (false, false, null, null),
            (parsed.GetValue(set.Check.Full), parsed.GetValue(set.Check.Affected), parsed.GetValue(set.Check.BaseRef), parsed.GetValue(set.Check.Output)));
    }

    /// <summary>
    /// The affected flag alone turns affected on, leaves full off and the
    /// positional argument unbound.
    /// </summary>
    /// <param name="set">The shared command set, built with a tool's texts.</param>
    public static void AffectedWithoutATarget(CliCommandSet set)
    {
        ParseResult parsed = set.Root.Parse(["check", "--affected"]);

        Assert.Empty(parsed.Errors);
        Assert.Equal(
            (true, false, null),
            (parsed.GetValue(set.Check.Affected), parsed.GetValue(set.Check.Full), parsed.GetValue(set.Check.Target)));
    }

    /// <summary>
    /// Without a command the root parses without errors to itself, and the
    /// parse gives the root's own action (the default help).
    /// </summary>
    /// <param name="set">The shared command set, built with a tool's texts.</param>
    public static void WithoutACommandTheRootParsesToItsOwnAction(CliCommandSet set)
    {
        ParseResult parsed = set.Root.Parse([]);

        Assert.Empty(parsed.Errors);
        Assert.Same(set.Root, parsed.CommandResult.Command);
        Assert.NotNull(parsed.Action);
    }
}
