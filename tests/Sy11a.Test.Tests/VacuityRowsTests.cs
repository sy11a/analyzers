namespace Sy11a.Test.Tests;

public sealed class VacuityRowsTests
{
    private const string Project = "tests/A.Tests";

    private static TestMethodIndex Parse(string source) => TestMethodIndex.Parse(source, TestContext.Current.CancellationToken);

    private static string Class(string name, string body, string attribute = "[Fact]")
    {
        return $$"""
            namespace N;

            public class {{name}}
            {
                {{attribute}}
                public void M()
                {
                    {{body}}
                }
            }
            """;
    }

    private static IReadOnlyList<VacuityRow> Compute(
        Dictionary<string, string> baseFiles,
        Dictionary<string, string> headFiles,
        string[] touched,
        IReadOnlySet<string>? eligible = null,
        Func<string, string?>? projectOf = null)
    {
        Func<string, string?> project = projectOf ?? (static path => path.StartsWith("tests/A.Tests/", StringComparison.Ordinal) ? Project : "tests/B.Tests");
        return VacuityRows.Compute(
            new HashSet<string>(touched, StringComparer.Ordinal),
            baseFiles.ToDictionary(static e => e.Key, e => Parse(e.Value), StringComparer.Ordinal),
            headFiles.ToDictionary(static e => e.Key, e => Parse(e.Value), StringComparer.Ordinal),
            project,
            project,
            eligible ?? new HashSet<string>([Project], StringComparer.Ordinal));
    }

    [Fact]
    public void ABodyEditIsACandidateWithItsBaseDeclaration()
    {
        IReadOnlyList<VacuityRow> rows = Compute(
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = Class("X", "int a = 1;") },
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = Class("X", "int a = 2;") },
            ["N.X.M"]);

        VacuityRow row = Assert.Single(rows);
        Assert.Equal("N.X.M", row.Key);
        Assert.Equal("tests/A.Tests/X.cs", row.Path);
        Assert.Equal(Project, row.Project);
        Assert.NotNull(row.Base);
    }

    [Fact]
    public void ANewMethodIsACandidateWithoutABase()
    {
        IReadOnlyList<VacuityRow> rows = Compute(
            [with(global::System.StringComparer.Ordinal)],
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = Class("X", "int a = 1;") },
            ["N.X.M"]);

        Assert.Null(Assert.Single(rows).Base);
    }

    [Fact]
    public void AFormatOnlyEditIsDropped()
    {
        IReadOnlyList<VacuityRow> rows = Compute(
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = Class("X", "int a = 1;") },
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = Class("X", "// now commented\n    int   a=1 ;") },
            ["N.X.M"]);

        Assert.Empty(rows);
    }

    [Fact]
    public void AddingOnlyThePinsMarkerIsDropped()
    {
        IReadOnlyList<VacuityRow> rows = Compute(
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = Class("X", "int a = 1;") },
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = Class("X", "int a = 1;", "[Fact]\n    [Trait(\"Pins\", \"keeps the old behaviour\")]") },
            ["N.X.M"]);

        Assert.Empty(rows);
    }

    [Fact]
    public void ARenameInTheSameClassIsDropped()
    {
        string baseText = Class("X", "int a = 1;");
        IReadOnlyList<VacuityRow> rows = Compute(
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = baseText },
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = baseText.Replace("void M()", "void Renamed()", StringComparison.Ordinal) },
            ["N.X.Renamed"]);

        Assert.Empty(rows);
    }

    [Fact]
    public void AMoveToAnotherClassAndFileIsDropped()
    {
        IReadOnlyList<VacuityRow> rows = Compute(
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = Class("X", "int a = 1;") },
            new(StringComparer.Ordinal) { ["tests/A.Tests/Y.cs"] = Class("Y", "int a = 1;") },
            ["N.Y.M"]);

        Assert.Empty(rows);
    }

    [Fact]
    public void AVanishedMethodStandsInForOneNewMethodOnly()
    {
        const string twin = """
            namespace N;

            public class Y
            {
                [Fact]
                public void M1() { int a = 1; }

                [Fact]
                public void M2() { int a = 1; }
            }
            """;
        IReadOnlyList<VacuityRow> rows = Compute(
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = Class("X", "int a = 1;").Replace("M()", "M() ", StringComparison.Ordinal) },
            new(StringComparer.Ordinal) { ["tests/A.Tests/Y.cs"] = twin },
            ["N.Y.M1", "N.Y.M2"]);

        Assert.Equal("N.Y.M2", Assert.Single(rows).Key);
    }

    [Fact]
    public void ANewMethodMatchingAMethodThatStillExistsIsACandidate()
    {
        const string both = """
            namespace N;

            public class X
            {
                [Fact]
                public void M() { int a = 1; }

                [Fact]
                public void Copy() { int a = 1; }
            }
            """;
        IReadOnlyList<VacuityRow> rows = Compute(
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = Class("X", "int a = 1;") },
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = both },
            ["N.X.Copy"]);

        Assert.Equal("N.X.Copy", Assert.Single(rows).Key);
    }

    [Fact]
    public void ASkippedMethodIsExcluded()
    {
        IReadOnlyList<VacuityRow> rows = Compute(
            [with(global::System.StringComparer.Ordinal)],
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = Class("X", "int a = 1;", "[Fact(Skip = \"later\")]") },
            ["N.X.M"]);

        Assert.Empty(rows);
    }

    [Fact]
    public void AnUntouchedMethodIsExcluded()
    {
        IReadOnlyList<VacuityRow> rows = Compute(
            [with(global::System.StringComparer.Ordinal)],
            new(StringComparer.Ordinal) { ["tests/A.Tests/X.cs"] = Class("X", "int a = 1;") },
            []);

        Assert.Empty(rows);
    }

    [Fact]
    public void AProjectNotReferencingTheTouchedProductionProjectIsExcluded()
    {
        IReadOnlyList<VacuityRow> rows = Compute(
            [with(global::System.StringComparer.Ordinal)],
            new(StringComparer.Ordinal)
            {
                ["tests/A.Tests/X.cs"] = Class("X", "int a = 1;"),
                ["tests/B.Tests/Z.cs"] = Class("Z", "int a = 1;"),
            },
            ["N.X.M", "N.Z.M"]);

        Assert.Equal("tests/A.Tests/X.cs", Assert.Single(rows).Path);
    }

    [Fact]
    public void AFileWithoutAProjectIsExcluded()
    {
        IReadOnlyList<VacuityRow> rows = Compute(
            [with(global::System.StringComparer.Ordinal)],
            new(StringComparer.Ordinal) { ["loose/X.cs"] = Class("X", "int a = 1;") },
            ["N.X.M"],
            projectOf: static _ => null);

        Assert.Empty(rows);
    }

    private static readonly Dictionary<string, string[]> _graph = new(StringComparer.Ordinal)
    {
        ["tests/Direct.Tests"] = ["src/Touched"],
        ["tests/Transitive.Tests"] = ["src/Mid"],
        ["tests/Other.Tests"] = ["src/Untouched"],
        ["tests/Large.Tests"] = ["src/Touched"],
        ["tests/Cycle.Tests"] = ["src/Cycle1"],
        ["src/Mid"] = ["src/Touched"],
        ["src/Cycle1"] = ["src/Cycle2"],
        ["src/Cycle2"] = ["src/Cycle1"],
    };

    [Fact]
    public void EligibleTestProjectsAreSmallOrMediumAndReachATouchedProject()
    {
        Dictionary<string, string> tests = new(StringComparer.Ordinal)
        {
            ["tests/Direct.Tests"] = "small",
            ["tests/Transitive.Tests"] = "medium",
            ["tests/Other.Tests"] = "small",
            ["tests/Large.Tests"] = "large",
            ["tests/Cycle.Tests"] = "small",
        };

        IReadOnlySet<string> eligible = VacuityRows.EligibleTestProjects(
            tests,
            ["src/Touched"],
            project => _graph.GetValueOrDefault(project) ?? []);

        Assert.Equal<IEnumerable<string>>(["tests/Direct.Tests", "tests/Transitive.Tests"], eligible.Order(StringComparer.Ordinal));
    }
}
