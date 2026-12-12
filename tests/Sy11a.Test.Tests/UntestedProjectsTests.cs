using System.Globalization;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class UntestedProjectsTests
{
    // One row per R-061 case; a name stands for `/w/<name>/<name>.csproj`, a token starting with `/` is a path as is.
    // Facts: `<kind>:<name>[:<target framework>]`, kind prod (no flag, no tier), test (IsTestProject, small), mtp
    // (IsTestingPlatformApplication "True", medium) or support (a tier, no flag). Inputs: `<name>=<ownCompile>[><ref>,...]`.
    // limitTo: `*` for none, else the names (empty: an empty set). Expected: the names `Find` reports, in order.
    public static TheoryData<string, string, string, string> Cases
    {
        get
        {
            return new()
            {
                // An untested production project is found; one a test project references is not.
                { "prod:Lib test:Lib.Tests", "Lib=1 Lib.Tests=1", "*", "Lib" },
                { "prod:Lib prod:Other test:Lib.Tests", "Lib=2 Other=1 Lib.Tests=1>Lib", "*", "Other" },
                // A reference from an IsTestingPlatformApplication project counts.
                { "prod:Lib mtp:Lib.Tests", "Lib=1 Lib.Tests=1>Lib", "*", string.Empty },
                // A reference from a test-support project does not count, nor a transitive one through it.
                { "prod:Lib support:Support", "Lib=1 Support=1>Lib", "*", "Lib" },
                { "prod:Lib support:Support test:Lib.Tests", "Lib=1 Support=1>Lib Lib.Tests=1>Support", "*", "Lib" },
                // Test-support and test projects without a referrer are not reported.
                { "support:Support test:Lib.Tests", "Support=3 Lib.Tests=1", "*", string.Empty },
                { "test:Lib.Tests", "Lib.Tests=3", "*", string.Empty },
                // No own Compile items, or no inputs entry: not reported.
                { "prod:Lib", "Lib=0", "*", string.Empty },
                { "prod:Lib prod:Other", "Other=1", "*", "Other" },
                // A test project without an inputs entry tests nothing.
                { "prod:Lib test:Lib.Tests", "Lib=1", "*", "Lib" },
                // limitTo checks only the listed projects; an empty one checks nothing.
                { "prod:Lib prod:Other", "Lib=1 Other=1", "Other", "Other" },
                { "prod:Lib", "Lib=1", string.Empty, string.Empty },
                // A multi-targeted project is reported once.
                { "prod:Lib:net8.0 prod:Lib:net10.0 test:Lib.Tests test:Lib.Tests", "Lib=1 Lib.Tests=1", "*", "Lib" },
                // The facts path is normalised before the lookup.
                { "prod:/w/Other/../Lib\\Lib.csproj prod:Other test:/w\\Lib.Tests/Lib.Tests.csproj", "Lib=1 Other=1 Lib.Tests=1>Lib", "*", "Other" },
                // The result is sorted ordinally.
                { "prod:Zeta prod:Other prod:Alpha prod:Lib", "Zeta=1 Other=1 Alpha=1 Lib=1", "*", "Alpha Lib Other Zeta" },
                // No facts: an empty list.
                { string.Empty, "Lib=1", "*", string.Empty },
            };
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Find_ReportsTheUntestedProductionProjects(string facts, string inputs, string limitTo, string expected)
    {
        HashSet<string>? limit = limitTo is "*" ? null : new(Names(limitTo), StringComparer.Ordinal);

        IReadOnlyList<string> untested = UntestedProjects.Find([.. Tokens(facts).Select(t => ParseFact(t))], ParseInputs(inputs), limit);

        Assert.Equal(Names(expected), untested, StringComparer.Ordinal);
    }

    private static string[] Tokens(string spec) => spec.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static IEnumerable<string> Names(string spec) => Tokens(spec).Select(n => Csproj(n));

    private static string Csproj(string name) => name.StartsWith('/', StringComparison.Ordinal) ? name : $"/w/{name}/{name}.csproj";

    private static TestProjectFacts ParseFact(string token)
    {
        string[] parts = token.Split(':', 3);
        string path = Csproj(parts[1]);
        string targetFramework = parts.Length > 2 ? parts[2] : string.Empty;
        (string isTestProject, string isTestingPlatformApplication, string tier) = parts[0] switch
        {
            "prod" => (string.Empty, string.Empty, string.Empty),
            "test" => ("true", string.Empty, "small"),
            "mtp" => (string.Empty, "True", "medium"),
            "support" => (string.Empty, string.Empty, "small"),
            _ => throw new ArgumentOutOfRangeException(nameof(token), token, "unknown kind"),
        };
        return new TestProjectFacts(path, isTestProject, isTestingPlatformApplication, tier, string.Empty, string.Empty, string.Empty, targetFramework);
    }

    private static Dictionary<string, UntestedInputs> ParseInputs(string spec)
    {
        Dictionary<string, UntestedInputs> map = [with(StringComparer.Ordinal)];
        foreach (string token in Tokens(spec))
        {
            string[] parts = token.Split('>');
            string[] own = parts[0].Split('=');
            IEnumerable<string> references = parts.Length > 1 ? parts[1].Split(',').Select(r => Csproj(r)) : [];
            map[Csproj(own[0])] = new UntestedInputs(
                int.Parse(own[1], CultureInfo.InvariantCulture),
                new HashSet<string>(references, StringComparer.Ordinal));
        }

        return map;
    }
}
