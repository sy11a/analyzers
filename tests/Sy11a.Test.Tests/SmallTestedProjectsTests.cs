namespace Sy11a.Test.Tests;

public sealed class SmallTestedProjectsTests
{
    private static Func<string, IReadOnlyList<string>> Graph(params (string From, string[] To)[] edges)
    {
        Dictionary<string, IReadOnlyList<string>> map = [with(StringComparer.Ordinal)];
        foreach ((string from, string[] to) in edges)
        {
            map[from] = to;
        }

        return path => map.TryGetValue(path, out IReadOnlyList<string>? references) ? references : [];
    }

    [Fact]
    public void Closure_IsTransitive()
    {
        IReadOnlySet<string> result = SmallTestedProjects.Compute(
            ["/w/T/T.csproj"],
            Graph(("/w/T/T.csproj", ["/w/A/A.csproj"]), ("/w/A/A.csproj", ["/w/B/B.csproj"]), ("/w/B/B.csproj", ["/w/C/C.csproj"])));

        Assert.Equal(
            ["/w/A/A.csproj", "/w/B/B.csproj", "/w/C/C.csproj", "/w/T/T.csproj"],
            result.Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    [Fact]
    public void ACycle_Terminates()
    {
        IReadOnlySet<string> result = SmallTestedProjects.Compute(
            ["/w/A/A.csproj"],
            Graph(("/w/A/A.csproj", ["/w/B/B.csproj"]), ("/w/B/B.csproj", ["/w/A/A.csproj"])));

        Assert.Equal(["/w/A/A.csproj", "/w/B/B.csproj"], result.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void Paths_AreNormalized_OnBothSides()
    {
        IReadOnlySet<string> result = SmallTestedProjects.Compute(
            ["/w/x/../T/T.csproj", "/w/T/T.csproj"],
            Graph(("/w/T/T.csproj", ["/w/T/../A/A.csproj"]), ("/w/A/A.csproj", ["/w/A/./A.csproj"])));

        Assert.Equal(["/w/A/A.csproj", "/w/T/T.csproj"], result.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }
}
