using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The recorded evaluation the parent answers the checks from (#1369 S2b): <see cref="RecordedEvaluation"/>'s name table holds
/// every name a caller asks (SY-POLICYVERSION, SYA1004), and <see cref="RecordedProjectEvaluation"/> answers from it - a name
/// outside the table is a programming error (InvalidOperationException), an unknown project and a recorded evaluation error are
/// ProjectEvaluationException (SY-LOAD at the call sites), and an unset property or item is empty.
/// </summary>
public sealed class RecordedProjectEvaluationTests
{
    private const string Project = "/repo/App/App.csproj";

    private static readonly EvaluatedProjectReference _reference = new("/repo/Core/Core.csproj", Project, 12, 6);

    private static RecordedProjectEvaluation Evaluation(params (string Path, RecordedProjectEntry Entry)[] entries)
        => new(entries.ToDictionary(e => e.Path, e => e.Entry, StringComparer.Ordinal));

    private static RecordedProjectEntry Entry(string? error = null, Dictionary<string, string>? properties = null, Dictionary<string, IReadOnlyList<string>>? items = null)
        => new(error, error is null ? [_reference] : [], properties ?? [with(StringComparer.Ordinal)], items ?? [with(StringComparer.Ordinal)]);

    // The names the callers ask, as they spell them: CheckPolicyRunner and ArchLoader (the version), RepositoryReadChecks (the
    // test-support marker, the read patterns, the reads item).
    [Fact]
    public void TheNameTable_HoldsEveryNameACallerAsks()
    {
        Assert.Equal(["Sy11aAnalyzersVersion", "Sy11aTestRepositoryReadPatterns", "Sy11aTestSupport"], RecordedEvaluation.PropertyNames.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(["Sy11aTestRepositoryReads"], RecordedEvaluation.ItemNames, StringComparer.Ordinal);
        Assert.Equal("Sy11aAnalyzersVersion", RecordedEvaluation.AnalyzersVersionProperty);
        Assert.Equal("Sy11aTestSupport", RecordedEvaluation.TestSupportProperty);
        Assert.Equal(Sy11a.Gate.ProjectItemPatterns.PatternsProperty, RecordedEvaluation.RepositoryReadPatternsProperty);
        Assert.Equal("Sy11aTestRepositoryReads", RecordedEvaluation.RepositoryReadsItem);
    }

    // Every name in the table is answered, none throws: the child records exactly these.
    [Fact]
    public void EveryNameInTheTable_IsAnswered()
    {
        RecordedProjectEvaluation evaluation = Evaluation((Project, Entry()));

        Assert.All(RecordedEvaluation.PropertyNames, name => Assert.Equal(string.Empty, evaluation.GetProperty(Project, name)));
        Assert.All(RecordedEvaluation.ItemNames, name => Assert.Empty(evaluation.ReadItems(Project, name)));
    }

    [Theory]
    [InlineData("TargetFramework")]
    [InlineData("sy11aanalyzersversion")]
    [InlineData("")]
    public void APropertyOutsideTheTable_IsAProgrammingError(string name)
    {
        RecordedProjectEvaluation evaluation = Evaluation((Project, Entry()));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => evaluation.GetProperty(Project, name));

        Assert.Equal($"the property {name} is not in the recorded evaluation's name table (RecordedEvaluation, #1369)", error.Message);
    }

    [Theory]
    [InlineData("Compile")]
    [InlineData("sy11atestrepositoryreads")]
    public void AnItemOutsideTheTable_IsAProgrammingError(string name)
    {
        RecordedProjectEvaluation evaluation = Evaluation((Project, Entry()));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => evaluation.ReadItems(Project, name));

        Assert.Equal($"the item {name} is not in the recorded evaluation's name table (RecordedEvaluation, #1369)", error.Message);
    }

    // The name check comes first: an outside name is a programming error also for a project the record does not know.
    [Fact]
    public void AnOutsideNameForAnUnknownProject_IsStillAProgrammingError()
        => Assert.Throws<InvalidOperationException>(() => RecordedProjectEvaluation.None.GetProperty(Project, "TargetFramework"));

    [Fact]
    public void AnUnknownProject_IsAnEvaluationFailureForEveryQuestion()
    {
        RecordedProjectEvaluation evaluation = Evaluation((Project, Entry()));
        const string other = "/repo/Other/Other.csproj";

        ProjectEvaluationException read = Assert.Throws<ProjectEvaluationException>(() => evaluation.Read(other));
        _ = Assert.Throws<ProjectEvaluationException>(() => evaluation.GetProperty(other, RecordedEvaluation.AnalyzersVersionProperty));
        _ = Assert.Throws<ProjectEvaluationException>(() => evaluation.ReadItems(other, RecordedEvaluation.RepositoryReadsItem));

        Assert.Equal(other, read.ProjectPath);
        Assert.Equal("the workspace load result recorded no evaluation of it (#1369)", read.Detail);
    }

    [Fact]
    public void None_KnowsNoProject()
        => Assert.Throws<ProjectEvaluationException>(() => RecordedProjectEvaluation.None.Read(Project));

    [Fact]
    public void ARecordedError_IsRaisedForEveryQuestion()
    {
        RecordedProjectEvaluation evaluation = Evaluation((Project, Entry(error: "MSB4025: not a project")));

        ProjectEvaluationException read = Assert.Throws<ProjectEvaluationException>(() => evaluation.Read(Project));
        ProjectEvaluationException property = Assert.Throws<ProjectEvaluationException>(() => evaluation.GetProperty(Project, RecordedEvaluation.TestSupportProperty));
        ProjectEvaluationException items = Assert.Throws<ProjectEvaluationException>(() => evaluation.ReadItems(Project, RecordedEvaluation.RepositoryReadsItem));

        Assert.All([read, property, items], failure => Assert.Equal("MSB4025: not a project", failure.Detail));
        Assert.Equal($"could not evaluate {Project}: MSB4025: not a project", read.Message);
    }

    [Fact]
    public void ARecordedEntry_IsAnswered()
    {
        RecordedProjectEvaluation evaluation = Evaluation((Project, Entry(
            properties: new(StringComparer.Ordinal) { [RecordedEvaluation.AnalyzersVersionProperty] = "1.2.3" },
            items: new(StringComparer.Ordinal) { [RecordedEvaluation.RepositoryReadsItem] = ["/repo/a.txt", "/repo/b.txt"] })));

        Assert.Equal([_reference], evaluation.Read(Project));
        Assert.Equal("1.2.3", evaluation.GetProperty(Project, RecordedEvaluation.AnalyzersVersionProperty));
        Assert.Equal(string.Empty, evaluation.GetProperty(Project, RecordedEvaluation.TestSupportProperty));
        Assert.Equal(["/repo/a.txt", "/repo/b.txt"], evaluation.ReadItems(Project, RecordedEvaluation.RepositoryReadsItem), StringComparer.Ordinal);
    }

    // The callers normalize their paths, and so does the record's key: a spelling with a '.' segment finds the same entry.
    [Fact]
    public void AProjectPath_IsLookedUpNormalized()
    {
        RecordedProjectEvaluation evaluation = Evaluation((Project, Entry(properties: new(StringComparer.Ordinal) { [RecordedEvaluation.AnalyzersVersionProperty] = "1.2.3" })));

        Assert.Equal("1.2.3", evaluation.GetProperty("/repo/App/./App.csproj", RecordedEvaluation.AnalyzersVersionProperty));
    }
}
