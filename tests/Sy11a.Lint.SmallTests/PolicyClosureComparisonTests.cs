using System.Security.Cryptography;
using System.Text;
using Sy11a.Lint.EndToEndTests;
using Xunit.Sdk;

namespace Sy11a.Lint.SmallTests;

// #1051: the embedded closure of the installed tool against the installed policy package's files.
public sealed class PolicyClosureComparisonTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "closure-cmp-" + Guid.NewGuid().ToString("N"));

    public PolicyClosureComparisonTests() => _ = Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Install(string name, string content)
    {
        File.WriteAllText(Path.Combine(_folder, name), content);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    }

    [Fact]
    public void FindMismatches_WhenTheFileMatches_ReturnsNothing()
    {
        string hash = Install("a.dll", "alpha");

        List<string> mismatches = PolicyClosureComparison.FindMismatches($"junk\nfile sy11a.analyzers a.dll {hash.ToLowerInvariant()}\nmore", _folder);

        Assert.Empty(mismatches);
    }

    [Fact]
    public void FindMismatches_WhenTheHashDiffers_NamesTheFileWithBothHashes()
    {
        string actual = Install("a.dll", "alpha");
        string embedded = new('A', 64);

        List<string> mismatches = PolicyClosureComparison.FindMismatches($"file sy11a.analyzers a.dll {embedded}", _folder);

        Assert.Equal([$"a.dll embedded {embedded} installed {actual}"], mismatches);
    }

    [Fact]
    public void FindMismatches_WhenTheFileIsMissing_SaysMissing()
    {
        string embedded = new('B', 64);

        List<string> mismatches = PolicyClosureComparison.FindMismatches($"file sy11a.analyzers gone.dll {embedded}", _folder);

        Assert.Equal([$"gone.dll embedded {embedded} installed (missing)"], mismatches);
    }

    [Fact]
    public void FindMismatches_IgnoresOtherPackagesAndMalformedLines()
    {
        string hash = Install("a.dll", "alpha");
        string closure = $"file other.package a.dll {new string('C', 64)}\nfile sy11a.analyzers a.dll short\nfile sy11a.analyzers a.dll {hash}";

        List<string> mismatches = PolicyClosureComparison.FindMismatches(closure, _folder);

        Assert.Empty(mismatches);
    }

    [Fact]
    public void FindMismatches_WithNoClosureLine_Fails()
        => _ = Assert.Throws<TrueException>(() => PolicyClosureComparison.FindMismatches("no closure here", _folder));
}
