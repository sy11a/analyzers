using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

internal static class MutationFixtures
{
    public const string Head = "0123456789abcdef0123456789abcdef01234567";

    public const string Base = "fedcba9876543210fedcba9876543210fedcba98";

    public static ManifestModule Module(string name, params string[] patterns) =>
        new(name, [.. patterns.Select(static p => Pattern(p))]);

    public static MutantResult Mutant(string file, int line, string status) =>
        new(file, line, 1, line, 5, status, "Arithmetic", "a", "b", ["T.Test"]);

    public static MutationRunResult Run(params MutantResult[] mutants) =>
        new("tests/T/T.csproj", "src/Prod/Prod.csproj", "small", mutants);

    private static NamespacePattern Pattern(string text)
    {
        Assert.True(NamespacePattern.TryParse(text, allowGlobal: true, out NamespacePattern? pattern));
        return pattern!;
    }
}
