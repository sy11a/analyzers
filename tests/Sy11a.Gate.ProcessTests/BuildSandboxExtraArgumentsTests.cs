using System.Reflection;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The test-only seam of the bwrap command line (#995 item 6): <c>BuildSandboxArguments.ExtraArguments</c>. Empty by
/// default, so the production sequence is exactly the plan's; the arguments a test appends come LAST among bwrap's own
/// options (after the working directory, before the <c>--</c> that starts the command); and the seam is internal, with no
/// public member to set it. The seam is static, so the rows share the process-state collection that nothing runs beside,
/// and every row puts it back to the empty list before it returns.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class BuildSandboxExtraArgumentsTests : IDisposable
{
    private const string Bubblewrap = "/usr/bin/bwrap";

    public void Dispose() => BuildSandboxArguments.ExtraArguments = [];

    private static IReadOnlyList<string> Build() =>
        BuildSandboxArguments.Build(new BuildSandbox([], [], Bubblewrap), "/work/dir", "/usr/bin/dotnet", ["build", "x.slnx"]);

    // Empty by default, and an empty seam adds nothing: the sequence ends with the working directory, the `--` and the
    // command, exactly as the plan builds it. A seam that defaulted to anything else would show here.
    [Fact]
    public void TheSeamIsEmptyByDefault_AndTheSequenceEndsWithTheWorkingDirectoryAndTheCommand()
    {
        Assert.Empty(BuildSandboxArguments.ExtraArguments);

        IReadOnlyList<string> arguments = Build();

        string[] tail = ["--chdir", "/work/dir", "--", "/usr/bin/dotnet", "build", "x.slnx"];
        Assert.Equal(tail, arguments.Skip(arguments.Count - tail.Length), StringComparer.Ordinal);
    }

    // The appended arguments go last among the sandbox's own options: everything before them is the sequence the empty
    // seam builds, they follow `--chdir <dir>` immediately, and the `--` with the command comes after them untouched.
    // Placing them before the `--chdir` or after the command would show as a different sequence here.
    [Fact]
    public void TheAppendedArguments_GoLastAmongBwrapsOwnOptions_BeforeTheCommandSeparator()
    {
        string[] baseline = [.. Build()];
        int chdir = Array.IndexOf(baseline, "--chdir");
        string[] extra = ["--bind", "/no/such/source", "/no/such/destination"];

        BuildSandboxArguments.ExtraArguments = extra;
        string[] withExtra = [.. Build()];

        string[] expected = [.. baseline[..(chdir + 2)], .. extra, .. baseline[(chdir + 2)..]];
        Assert.Equal(expected, withExtra, StringComparer.Ordinal);
        Assert.Equal("--", withExtra[chdir + 2 + extra.Length], StringComparer.Ordinal);
    }

    // The seam is internal only: there is no public member of the class that sets it, so only a friend assembly reaches
    // it, and the default is the empty list a friend sees.
    [Fact]
    public void TheSeamIsInternal_NotPartOfThePublicSurface()
    {
        Assert.Null(typeof(BuildSandboxArguments).GetProperty("ExtraArguments", BindingFlags.Public | BindingFlags.Static));
        Assert.NotNull(typeof(BuildSandboxArguments).GetProperty("ExtraArguments", BindingFlags.NonPublic | BindingFlags.Static));
        Assert.DoesNotContain(
            typeof(BuildSandboxArguments).GetMembers(BindingFlags.Public | BindingFlags.Static),
            member => member.Name.Contains("Extra", StringComparison.Ordinal));
    }

    // The seam is never null: a null list is refused where it enters the sequence rather than spread as a null argument.
    [Fact]
    public void ANullSeam_IsRefusedWhereItEntersTheSequence()
    {
        BuildSandboxArguments.ExtraArguments = null!;

        _ = Assert.Throws<ArgumentNullException>(() => Build());
    }
}
