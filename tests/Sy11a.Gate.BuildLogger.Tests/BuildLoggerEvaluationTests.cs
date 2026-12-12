using System.Collections;

namespace Sy11a.Gate.BuildLogger.Tests;

public sealed class BuildLoggerEvaluationTests
{
    private const string ProjectFile = "/work/App/App.csproj";

    private static LoggerHarness StartedProject()
    {
        LoggerHarness harness = new();
        harness.Raise(MsBuildEvents.ProjectStarted(ProjectFile), MsBuildEvents.Context(projectContextId: 1));
        return harness;
    }

    private static BuildEvidenceProject OnlyProject(BuildEvidence record) => Assert.Single(record.Projects);

    [Fact]
    public void Properties_KeepOnlyTheFixedNames_FromBothShapes()
    {
        using LoggerHarness harness = StartedProject();
        object[] properties =
        [
            new DictionaryEntry("TreatWarningsAsErrors", "true"),
            new DictionaryEntry("NotOnTheList", "x"),
            new DictionaryEntry("AnalysisLevel", value: null),
            new DictionaryEntry(42, "y"),
            new ReflectedProperty("NETCoreSdkVersion", "10.0.106"),
            new ReflectedProperty("TreatWarningsAsErrors", "ignored-duplicate"),
            new ReflectedProperty("NotOnTheList", "z"),
            new ReflectedProperty("AnalysisMode", EvaluatedValue: null),
        ];

        harness.Raise(MsBuildEvents.EvaluationFinished(properties, items: null), MsBuildEvents.Context(projectContextId: 1));
        BuildEvidenceProject project = OnlyProject(harness.ShutdownAndRead());

        Assert.Equal(2, project.Properties.Count);
        Assert.Equal("10.0.106", project.Properties["NETCoreSdkVersion"]);
        Assert.Equal("true", project.Properties["TreatWarningsAsErrors"]);
    }

    [Fact]
    public void NullPropertiesAndItems_RecordNothing_WithoutError()
    {
        using LoggerHarness harness = StartedProject();

        harness.Raise(MsBuildEvents.EvaluationFinished(properties: null, items: null), MsBuildEvents.Context(projectContextId: 1));
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(OnlyProject(record).Properties);
        Assert.Empty(OnlyProject(record).PackageReferences);
        Assert.Empty(record.LoggerErrors);
    }

    [Fact]
    public void EvaluationWithoutAnEvaluationId_IsIgnored()
    {
        using LoggerHarness harness = StartedProject();

        harness.Raise(MsBuildEvents.EvaluationFinished(new object[] { new DictionaryEntry("AnalysisLevel", "latest") }, items: null), context: null);

        Assert.Empty(OnlyProject(harness.ShutdownAndRead()).Properties);
    }

    [Fact]
    public void PackageReferences_AreReadFromBothShapes_KeepingOnlyVersionOverride()
    {
        using LoggerHarness harness = StartedProject();
        object?[] items =
        [
            new DictionaryEntry("PackageReference", new FakeTaskItem("Cross.Node", ("VersionOverride", "1.0.0"), ("Version", "9"))),
            new DictionaryEntry("packagereference", new FakeTaskItem("Plain")),
            new DictionaryEntry("Compile", new FakeTaskItem("a.cs")),
            new DictionaryEntry("PackageReference", "not a task item"),
            null,
            new KeyValuePair<string, List<object>>(
                "PackageReference", [new FakeTaskItem("In.Process", ("versionoverride", "2.0.0")), "not a task item"]),
            new KeyValuePair<string, List<object>>("Compile", [new FakeTaskItem("b.cs")]),
            new KeyValuePair<string, int>("PackageReference", 5),
            new KeyValuePair<int, List<object>>(1, [new FakeTaskItem("Keyless")]),
        ];

        harness.Raise(MsBuildEvents.EvaluationFinished(properties: null, items), MsBuildEvents.Context(projectContextId: 1));
        IReadOnlyList<BuildEvidenceItem> references = OnlyProject(harness.ShutdownAndRead()).PackageReferences;

        Assert.Equal(["Cross.Node", "Plain", "In.Process"], [.. references.Select(static r => r.Spec)]);
        Assert.Equal("1.0.0", Assert.Single(references[0].Metadata).Value);
        Assert.Empty(references[1].Metadata);
        Assert.Equal("2.0.0", references[2].Metadata["VersionOverride"]);
    }

    [Fact]
    public void ASnapshotThatSettlesWithinFiveAttempts_IsRecordedWhole()
    {
        using LoggerHarness harness = StartedProject();
        FlakyEnumerable properties = new(
            new object[] { new DictionaryEntry("AnalysisLevel", "latest") },
            static () => new InvalidOperationException("Collection was modified"),
            failures: 4);
        FlakyEnumerable items = new(
            new object[] { new DictionaryEntry("PackageReference", new FakeTaskItem("Late.Package")) },
            static () => new InvalidOperationException("Collection was modified"),
            failures: 4);

        harness.Raise(MsBuildEvents.EvaluationFinished(properties, items), MsBuildEvents.Context(projectContextId: 1));
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(5, properties.Enumerations);
        Assert.Equal(5, items.Enumerations);
        Assert.Equal("latest", OnlyProject(record).Properties["AnalysisLevel"]);
        Assert.Equal("Late.Package", Assert.Single(OnlyProject(record).PackageReferences).Spec);
        Assert.Empty(record.LoggerErrors);
    }

    [Fact]
    public void PropertiesThatNeverSettle_FailClosed_AfterFiveAttempts_AndSkipTheItems()
    {
        using LoggerHarness harness = StartedProject();
        FlakyEnumerable properties = new(Array.Empty<object>(), static () => new InvalidOperationException("Collection was modified"), int.MaxValue);
        FlakyEnumerable items = new(Array.Empty<object>(), static () => new InvalidOperationException("never read"), int.MaxValue);

        harness.Raise(MsBuildEvents.EvaluationFinished(properties, items), MsBuildEvents.Context(projectContextId: 1));
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(5, properties.Enumerations);
        Assert.Equal(0, items.Enumerations);
        Assert.Equal(
            ["could not snapshot the properties for project '/work/App/App.csproj' after 5 attempts: InvalidOperationException: Collection was modified"],
            record.LoggerErrors);
    }

    [Fact]
    public void PackageReferencesThatNeverSettle_FailClosed_KeepingTheProperties()
    {
        using LoggerHarness harness = StartedProject();
        FlakyEnumerable items = new(Array.Empty<object>(), static () => new InvalidOperationException("Collection was modified"), int.MaxValue);

        harness.Raise(
            MsBuildEvents.EvaluationFinished(new object[] { new DictionaryEntry("AnalysisLevel", "latest") }, items),
            MsBuildEvents.Context(projectContextId: 1));
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(5, items.Enumerations);
        Assert.Equal("latest", OnlyProject(record).Properties["AnalysisLevel"]);
        Assert.Empty(OnlyProject(record).PackageReferences);
        Assert.Equal(
            ["could not snapshot the PackageReferences for project '/work/App/App.csproj' after 5 attempts: InvalidOperationException: Collection was modified"],
            record.LoggerErrors);
    }

    // Opus batch 92985711 minor 3: the snapshot failure quotes the project path and the exception message raw in the
    // record; the reader, their one sink, shows the first 400 characters, marked as cut, neutralised once.
    [Fact]
    public void ASnapshotFailureWithAnOverlongProjectPath_IsRecordedRaw_AndShownCutThenNeutralised()
    {
        using LoggerHarness harness = new();
        string projectFile = "/work/" + string.Concat(Enumerable.Repeat("d\n", 300)) + "App.csproj";
        harness.Raise(MsBuildEvents.ProjectStarted(projectFile), MsBuildEvents.Context(projectContextId: 1));

        harness.RaiseEvaluationWhosePropertiesThrow(static () => new InvalidOperationException("busy\n`now`"));

        string error = $"could not snapshot the properties for project '{projectFile}' after 5 attempts: InvalidOperationException: busy\n`now`";
        Assert.Equal([error], harness.ShutdownAndRead().LoggerErrors);
        Assert.Equal(
            [LoggerHarness.Shown(error[..400].Replace("\n", "\\u000A", StringComparison.Ordinal) + " [cut]")],
            harness.ShownLoggerErrors());
    }

    [Fact]
    public void FailureInAnUnknownProjectContext_NamesTheContextId()
    {
        using LoggerHarness harness = new();
        FlakyEnumerable properties = new(Array.Empty<object>(), static () => new InvalidOperationException("busy"), int.MaxValue);

        harness.Raise(MsBuildEvents.EvaluationFinished(properties, items: null), MsBuildEvents.Context(projectContextId: 8));

        Assert.Equal(
            ["could not snapshot the properties for project context id 8 after 5 attempts: InvalidOperationException: busy"],
            harness.ShutdownAndRead().LoggerErrors);
    }
}
