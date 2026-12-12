using System.Globalization;
using System.Text;
using Sy11a.Arch.Cli;
using static Sy11a.Arch.Tests.RulePassHarness;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// LCOM4 per class, struct and record (0004 R-030), computed in memory.
/// </summary>
public sealed class ArchLcom4Tests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<Lcom4Calculator.Report> ComputeAsync(params ProjectSpec[] specs)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(specs, Token);
        return Lcom4Calculator.Compute(solution.Loaded, Token);
    }

    private static string TwoGroups(string name)
        => $"public class {name}\n{{\n    private int a;\n    private int b;\n    public int GetA() {{ return a; }}\n    public void SetA(int value) {{ a = value; }}\n    public int GetB() {{ return b; }}\n}}\n";

    [Fact]
    public async Task Compute_AClassWithTwoDisjointGroupsOfMembersIsTwoAsync()
    {
        Lcom4Calculator.Report report = await ComputeAsync(Project("App", $"namespace Acme\n{{\n{TwoGroups("Split")}}}\n"));

        Lcom4Calculator.TypeResult split = Assert.Single(report.Types);
        Assert.Equal("Acme.Split", split.FullName);
        Assert.Equal((2, 3, 2), (split.Lcom4, split.Methods, split.Fields));
        Assert.Equal(0, report.Trimmed);
    }

    [Fact]
    public async Task Compute_AMethodThatCallsAnotherJoinsTheirGroupsAsync()
    {
        const string Source =
            "namespace Acme\n{\n"
            + "    public class Together { private int a; private int b; public int GetA() { return a; } public int GetB() { return b + GetA(); } }\n"
            + "    public class Apart { private int a; private int b; public int GetA() { return a; } public int GetB() { return b; } }\n"
            + "}\n";

        Lcom4Calculator.Report report = await ComputeAsync(Project("App", Source));

        Assert.Equal(["Acme.Apart"], report.Types.Select(t => t.FullName), StringComparer.Ordinal);
    }

    [Fact]
    public async Task Compute_AConstructorDoesNotGlueTheGroupsAsync()
    {
        const string Source =
            "namespace Acme\n{\n"
            + "    public class WithCtor\n    {\n"
            + "        private int a;\n        private int b;\n"
            + "        public WithCtor() { a = 1; b = 2; }\n"
            + "        public int GetA() { return a; }\n        public int GetB() { return b; }\n"
            + "    }\n"
            + "}\n";

        Lcom4Calculator.Report report = await ComputeAsync(Project("App", Source));

        Lcom4Calculator.TypeResult type = Assert.Single(report.Types);
        Assert.Equal((2, 2), (type.Lcom4, type.Methods));
    }

    [Fact]
    public async Task Compute_AnAutoPropertyIsAFieldThatJoinsTheMethodsThatUseItAsync()
    {
        const string Source =
            "namespace Acme\n{\n"
            + "    public class Shared { public int X { get; set; } public int GetX() { return X; } public int Twice() { return X * 2; } }\n"
            + "    public class Own { public int X { get; set; } public int Y { get; set; } public int GetX() { return X; } public int GetY() { return Y; } }\n"
            + "}\n";

        Lcom4Calculator.Report report = await ComputeAsync(Project("App", Source));

        Lcom4Calculator.TypeResult own = Assert.Single(report.Types);
        Assert.Equal("Acme.Own", own.FullName);
        Assert.Equal((2, 2, 2), (own.Lcom4, own.Methods, own.Fields));
    }

    [Fact]
    public async Task Compute_ExpressionBodiedMembersCountLikeBlockBodiesAsync()
    {
        const string Source =
            "namespace Acme\n{\n"
            + "    public class Expr { private int a; private int b; public int GetA() => a; public int GetB() => b; public int Sum() => a + b; }\n"
            + "    public class Chain { private int a; public int GetA() => a; public int Twice() => GetA() * 2; public int Again() => Twice(); }\n"
            + "}\n";

        Lcom4Calculator.Report report = await ComputeAsync(Project("App", Source));

        Assert.Empty(report.Types);
    }

    [Fact]
    public async Task Compute_APartialTypeOverTwoFilesIsOneTypeAsync()
    {
        ProjectSpec project = new(
            "App",
            IsTest: false,
            [
                new SourceFile("First.cs", "namespace Acme { public partial class Part { private int a; public int GetA() { return a; } } }"),
                new SourceFile("Second.cs", "namespace Acme { public partial class Part { private int b; public int GetB() { return b; } } }"),
            ]);

        Lcom4Calculator.Report report = await ComputeAsync(project);

        Lcom4Calculator.TypeResult part = Assert.Single(report.Types);
        Assert.Equal((2, 2, 2), (part.Lcom4, part.Methods, part.Fields));
    }

    [Fact]
    public async Task Compute_APartialTypeWhosePartsCallEachOtherIsOneComponentAsync()
    {
        ProjectSpec project = new(
            "App",
            IsTest: false,
            [
                new SourceFile("First.cs", "namespace Acme { public partial class Part { private int a; public int GetA() { return a; } } }"),
                new SourceFile("Second.cs", "namespace Acme { public partial class Part { private int b; public int GetB() { return b + GetA(); } } }"),
            ]);

        Lcom4Calculator.Report report = await ComputeAsync(project);

        Assert.Empty(report.Types);
    }

    [Fact]
    public async Task Compute_ATypeWithNoMethodIsNotReportedAsync()
    {
        const string Source =
            "namespace Acme\n{\n"
            + "    public class OnlyFields { private int a; private int b; }\n"
            + "    public class OnlyCtor { private int a; private int b; public OnlyCtor() { a = 1; b = 2; } }\n"
            + "}\n";

        Lcom4Calculator.Report report = await ComputeAsync(Project("App", Source));

        Assert.Empty(report.Types);
    }

    [Fact]
    public async Task Compute_ARecordAndARecordStructAreJudgedOnTheirDeclaredMembersOnlyAsync()
    {
        const string Source =
            "namespace Acme\n{\n"
            + "    public record Rec { private int a; private int b; public int GetA() { return a; } public int GetB() { return b; } }\n"
            + "    public record struct Pt { private int a; private int b; public int GetA() { return a; } public int GetB() { return b; } }\n"
            + "}\n";

        Lcom4Calculator.Report report = await ComputeAsync(Project("App", Source));

        Assert.Equal(["Acme.Pt", "Acme.Rec"], report.Types.Select(t => t.FullName), StringComparer.Ordinal);
        Assert.All(report.Types, t => Assert.Equal((2, 2, 2), (t.Lcom4, t.Methods, t.Fields)));
    }

    [Fact]
    public async Task Compute_ARecordWithOneGluedGroupIsNotReportedAsync()
    {
        const string Source = "namespace Acme { public record Glued { private int a; public int GetA() { return a; } public int Twice() { return GetA() * 2; } } }";

        Lcom4Calculator.Report report = await ComputeAsync(Project("App", Source));

        Assert.Empty(report.Types);
    }

    [Fact]
    public async Task Compute_TypesAreSortedByLcom4ThenNameAndTheNamesCarryNoGlobalPrefixAsync()
    {
        const string ThreeGroups =
            "public class Three\n{\n    private int a;\n    private int b;\n    private int c;\n"
            + "    public int GetA() { return a; }\n    public int GetB() { return b; }\n    public int GetC() { return c; }\n}\n";
        string source = "namespace Acme\n{\n" + TwoGroups("Zed") + TwoGroups("Alpha") + ThreeGroups + "}\n" + TwoGroups("Top");

        Lcom4Calculator.Report report = await ComputeAsync(Project("App", source));

        Assert.Equal(["Acme.Three", "Acme.Alpha", "Acme.Zed", "Top"], report.Types.Select(t => t.FullName), StringComparer.Ordinal);
        Assert.DoesNotContain(report.Types, t => t.FullName.Contains("global::", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Compute_OnlyTheFirstTwentyAreKeptAndTheRestIsCountedAsync()
    {
        StringBuilder source = new("namespace Acme\n{\n");
        for (int i = 0; i < 23; i++)
        {
            _ = source.Append(TwoGroups("C" + i.ToString("00", CultureInfo.InvariantCulture)));
        }

        _ = source.Append("}\n");

        Lcom4Calculator.Report report = await ComputeAsync(Project("App", source.ToString()));

        Assert.Equal(20, report.Types.Count);
        Assert.Equal(3, report.Trimmed);
        Assert.Equal("Acme.C00", report.Types[0].FullName);
        Assert.Equal("Acme.C19", report.Types[^1].FullName);
    }

    [Fact]
    public async Task Compute_AnAffectedFilterIsAppliedBeforeTheCutAsync()
    {
        StringBuilder other = new("namespace Acme\n{\n");
        for (int i = 0; i < 21; i++)
        {
            _ = other.Append(TwoGroups("C" + i.ToString("00", CultureInfo.InvariantCulture)));
        }

        _ = other.Append("}\n");
        using InMemorySolution solution = await InMemorySolution.CreateAsync([Project("Other", other.ToString()), Project("Affected", TwoGroups("Zed"))], Token);
        HashSet<string> allowed = [with(StringComparer.Ordinal), "/work/Affected/Affected.csproj"];

        Lcom4Calculator.Report all = Lcom4Calculator.Compute(solution.Loaded, Token);
        Lcom4Calculator.Report affected = Lcom4Calculator.Compute(solution.Loaded, allowed, Token);

        Assert.DoesNotContain(all.Types, t => t.FullName is "Zed");
        Assert.Equal(2, all.Trimmed);
        Assert.Equal(["Zed"], affected.Types.Select(t => t.FullName), StringComparer.Ordinal);
        Assert.Equal(0, affected.Trimmed);
    }

    [Fact]
    public async Task Compute_ATypeFilterKeepsOnlyThoseTypesAndNullKeepsAllAsync()
    {
        string source = "namespace Acme\n{\n" + TwoGroups("Alpha") + TwoGroups("Beta") + TwoGroups("Gamma") + "}\n";
        using InMemorySolution solution = await InMemorySolution.CreateAsync([Project("App", source)], Token);
        HashSet<string> wanted = [with(StringComparer.Ordinal), "Acme.Gamma", "Acme.Alpha", "Acme.Missing"];

        Lcom4Calculator.Report filtered = Lcom4Calculator.Compute(solution.Loaded, allowedProjectPaths: null, wanted, Token);
        Lcom4Calculator.Report unfiltered = Lcom4Calculator.Compute(solution.Loaded, allowedProjectPaths: null, allowedTypeFullNames: null, Token);

        Assert.Equal(["Acme.Alpha", "Acme.Gamma"], filtered.Types.Select(t => t.FullName), StringComparer.Ordinal);
        Assert.Equal(0, filtered.Trimmed);
        Assert.Equal(["Acme.Alpha", "Acme.Beta", "Acme.Gamma"], unfiltered.Types.Select(t => t.FullName), StringComparer.Ordinal);
        Assert.Equal(["Acme.Alpha", "Acme.Beta", "Acme.Gamma"], Lcom4Calculator.Compute(solution.Loaded, Token).Types.Select(t => t.FullName), StringComparer.Ordinal);
    }

    [Fact]
    public async Task Compute_AnInitAndARequiredAutoPropertyAreFieldNodesAsync()
    {
        const string Source =
            "namespace Acme\n{\n"
            + "    public class Init { public int X { get; init; } public int Y { get; init; } public int GetX() { return X; } public int GetY() { return Y; } }\n"
            + "    public class Req { public required int X { get; set; } public required int Y { get; set; } public int GetX() { return X; } public int GetY() { return Y; } }\n"
            + "}\n";

        Lcom4Calculator.Report report = await ComputeAsync(Project("App", Source));

        Assert.Equal(["Acme.Init", "Acme.Req"], report.Types.Select(t => t.FullName), StringComparer.Ordinal);
        Assert.All(report.Types, t => Assert.Equal((2, 2, 2), (t.Lcom4, t.Methods, t.Fields)));
    }

    [Fact]
    public async Task Compute_APropertyOverAFieldOfYourOwnHasMethodAccessorsJoinedThroughTheFieldAsync()
    {
        const string Source =
            "namespace Acme\n{\n"
            + "    public class Manual\n    {\n"
            + "        private int _x;\n"
            + "        public int X { get { return _x; } set { _x = value; } }\n"
            + "        public int Other() { return 1; }\n"
            + "    }\n"
            + "}\n";

        Lcom4Calculator.Report report = await ComputeAsync(Project("App", Source));

        Lcom4Calculator.TypeResult type = Assert.Single(report.Types);
        Assert.Equal((2, 3, 1), (type.Lcom4, type.Methods, type.Fields));
    }

    [Fact]
    public async Task Section_NamesTheNumberOfTypesLeftOutAsync()
    {
        StringBuilder source = new("namespace Acme\n{\n");
        for (int i = 0; i < 23; i++)
        {
            _ = source.Append(TwoGroups("C" + i.ToString("00", CultureInfo.InvariantCulture)));
        }

        _ = source.Append("}\n");

        (string sections, _) = await ReportHarness.FullAsync("version: 1\nrules: []\n", [Project("App", source.ToString())], string.Empty, Token);

        string lcom4 = sections[sections.IndexOf("### LCOM4", StringComparison.Ordinal)..];
        Assert.Contains("| Acme.C19 | 2 | 3 | 2 |", lcom4, StringComparison.Ordinal);
        Assert.DoesNotContain("| Acme.C20 |", lcom4, StringComparison.Ordinal);
        Assert.Contains("3 more", lcom4, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Section_NamesATypeInTheGlobalNamespaceWithoutAPrefixAsync()
    {
        (string sections, _) = await ReportHarness.FullAsync("version: 1\nrules: []\n", [Project("App", TwoGroups("Top"))], string.Empty, Token);

        Assert.Contains("| Top | 2 | 3 | 2 |", sections, StringComparison.Ordinal);
        Assert.DoesNotContain("global::", sections, StringComparison.Ordinal);
    }
}
