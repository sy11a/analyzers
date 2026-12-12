using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #841: <see cref="TrustRoots.ResolvedPlain(string)"/> re-checks the RESOLVED path: a link whose target spells a backslash
/// (an ordinary name character on Unix) is refused like a spelled input.
/// </summary>
public sealed class TrustRootsResolvedLinkTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-resolved-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string LinkTo(string targetName)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string target = Path.Combine(_root, targetName);
        string link = Path.Combine(_root, "link.dll");
        File.WriteAllText(target, "x");
        try
        {
            _ = File.CreateSymbolicLink(link, target);
        }
        catch (IOException)
        {
            Assert.Skip("symbolic links cannot be created here");
        }

        return link;
    }

    [Fact]
    public void ResolvedPlain_ALinkToAPlainFile_Resolves() =>
        Assert.NotNull(TrustRoots.ResolvedPlain(LinkTo("target.dll")));

    [Theory]
    [InlineData(@"a\b.dll")]
    [InlineData(@"meziantou.analyzer\3.0.318\Meziantou.Analyzer.dll")]
    public void ResolvedPlain_ALinkToAFileNamedWithBackslashes_IsNull(string targetName) =>
        Assert.Null(TrustRoots.ResolvedPlain(LinkTo(targetName)));
}
