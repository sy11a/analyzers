using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1473 (PR #1484 review minor 1): a NuGet feed candidate that is the gate's TMPDIR or contains it is refused, fail closed:
/// its read-only bind back would show the host's TMPDIR inside the sandbox - the .NET diagnostics sockets and debugger FIFOs
/// the host's builds keep there and every sibling run tree - over the tmpfs that closes it. The rows place TMPDIR at
/// <c>&lt;home&gt;/.cache/ci/tmp</c>, local-ci's shape, so the candidates lie under the closed ~/.cache the validator judges;
/// a feed under TMPDIR (a run's own folder) contains no TMPDIR and is kept. TMPDIR is process wide, so the class runs in the
/// serial collection. On the base of the minors (5fa3cf96b) the refusal rows fail (both candidates were kept).
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
public sealed class SandboxBindValidatorTempDirectoryTests : IDisposable
{
    private readonly string _root = PathHelper.ResolveFinal(Directory.CreateTempSubdirectory("sy11a-feed-tmpdir-").FullName)
        ?? throw new InvalidOperationException("the fixture root does not resolve");

    private readonly string _home;

    private readonly string _temp;

    public SandboxBindValidatorTempDirectoryTests()
    {
        _home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        _temp = Directory.CreateDirectory(Path.Combine(_home, ".cache", "ci", "tmp")).FullName;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private IReadOnlyList<string> Validate(string candidate)
    {
        using EnvironmentScope scope = new(("TMPDIR", _temp));
        return SandboxBindValidator.Validate([candidate], _home);
    }

    [Theory]
    [InlineData("ci")]
    [InlineData("ci/tmp")]
    [InlineData("ci/tmp/")]
    public void AFeedThatIsOrContainsTheTempDirectory_IsRefused(string below)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the sandbox bind check is Linux only");
        string candidate = Path.Combine(_home, ".cache", below);
        string full = Path.TrimEndingDirectorySeparator(candidate);

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => Validate(candidate));

        Assert.Equal(
            $"sandbox read-only path {full} is or contains the gate's TMPDIR ({_temp}), which the sandbox closes with a tmpfs; binding it back would reopen the .NET diagnostics sockets and FIFOs the host's builds keep there and the other runs' trees; name a feed folder that does not contain TMPDIR (decision 0009, #1473)",
            refused.Message);
    }

    // Through a link: a candidate under ~/.cache whose real path is the TMPDIR's parent is refused by that real path.
    [Fact]
    public void AFeedLinkedToAFolderThatContainsTheTempDirectory_IsRefused()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the sandbox bind check is Linux only");
        string link = Directory.CreateSymbolicLink(Path.Combine(_home, ".cache", "feed"), Path.Combine(_home, ".cache", "ci")).FullName;

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => Validate(link));

        Assert.StartsWith($"sandbox read-only path {link} is or contains the gate's TMPDIR ({_temp})", refused.Message, StringComparison.Ordinal);
    }

    // The control: a feed folder under TMPDIR is kept.
    [Fact]
    public void AFeedUnderTheTempDirectory_IsKept()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the sandbox bind check is Linux only");
        string feed = Directory.CreateDirectory(Path.Combine(_temp, "feed")).FullName;

        Assert.Equal([feed], Validate(feed), StringComparer.Ordinal);
    }
}
