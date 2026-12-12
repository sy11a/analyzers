using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

public sealed class BuildLoggerShutdownTests
{
    // The words the logger records before the message of a NotSupportedException its evaluation handler caught.
    private const string HandlerFailure = "ProjectEvaluationFinishedEventArgs: NotSupportedException: ";

    [Fact]
    public void Shutdown_WritesTheRecord_CreatingItsDirectory_AndLeavesNoTemporaryFile()
    {
        using LoggerHarness harness = new();
        harness.Raise(new BuildFinishedEventArgs(string.Empty, string.Empty, succeeded: true), context: null);

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.True(record.Succeeded);
        Assert.Equal(BuildEvidence.CurrentSchemaVersion, record.SchemaVersion);
        Assert.Equal(["record.json"], [.. Directory.GetFiles(Path.GetDirectoryName(harness.RecordPath)!).Select(static f => Path.GetFileName(f))]);
    }

    [Fact]
    public void Shutdown_ReplacesAnExistingRecord()
    {
        using LoggerHarness harness = new();
        _ = Directory.CreateDirectory(Path.GetDirectoryName(harness.RecordPath)!);
        File.WriteAllText(harness.RecordPath, "stale");

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.False(record.Succeeded);
    }

    [Fact]
    public void Shutdown_WhenTheRecordCannotBeWritten_ThrowsLoggerException_AndRemovesTheTemporaryFile()
    {
        using TempDirectory directory = new();
        string blocked = directory.Combine("blocked");
        _ = Directory.CreateDirectory(blocked);
        Sy11aBuildLogger logger = new() { Parameters = blocked };
        logger.Initialize(new FakeEventSource());

        LoggerException failure = Assert.Throws<LoggerException>(() => logger.Shutdown());

        Assert.StartsWith($"sy11a build logger: could not write the record '{blocked}': ", failure.Message, StringComparison.Ordinal);
        Assert.NotNull(failure.InnerException);
        Assert.DoesNotContain(Directory.GetFileSystemEntries(directory.Path), static e => e.EndsWith(".tmp", StringComparison.Ordinal));
        Assert.True(Directory.Exists(blocked));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void WithoutARecordPath_InitializeRecordsTheError_AndShutdownThrows(string? parameters)
    {
        Sy11aBuildLogger logger = new() { Parameters = parameters };
        FakeEventSource source = new();

        logger.Initialize(source);
        LoggerException failure = Assert.Throws<LoggerException>(() => logger.Shutdown());

        Assert.Equal("sy11a build logger: no record path was given, no record was written", failure.Message);
    }

    [Fact]
    public void Initialize_WithoutAnEventSource_Throws()
    {
        Sy11aBuildLogger logger = new() { Parameters = "x" };

        _ = Assert.Throws<ArgumentNullException>(() => logger.Initialize(null!));
    }

    [Fact]
    public void ErrorsAndWarnings_AreRecorded_WithTheirLocationAndTask()
    {
        using LoggerHarness harness = new();
        BuildEventContext context = harness.StartTask("Csc", "/sdk/Microsoft.Build.Tasks.CodeAnalysis.dll");

        harness.Raise(MsBuildEvents.Error("CS0001", "CSC", 0, 0, "tool failed"), context);
        harness.Raise(MsBuildEvents.Warning("CA1014", "/work/App/a.cs", 3, 7, "rooted"), context);
        harness.Raise(MsBuildEvents.Warning("CA2000", "rel/a.cs", 4, 0, "relative with a line"), context: null);
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(["error", "warning", "warning"], [.. record.Diagnostics.Select(static d => d.Severity)]);
        Assert.Equal(string.Empty, record.Diagnostics[0].File);
        Assert.Equal("/work/App/a.cs", record.Diagnostics[1].File);
        Assert.Equal(("rel/a.cs", 4), (record.Diagnostics[2].File, record.Diagnostics[2].Line));
        Assert.Equal(["Csc", "Csc", string.Empty], [.. record.Diagnostics.Select(static d => d.TaskName)]);
        Assert.Equal("/work/App/App.csproj", record.Diagnostics[0].ProjectPath);
        Assert.Null(record.Diagnostics[2].ProjectPath);
    }

    [Theory]
    [InlineData(typeof(NullReferenceException))]
    [InlineData(typeof(InvalidCastException))]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(KeyNotFoundException))]
    [InlineData(typeof(IndexOutOfRangeException))]
    [InlineData(typeof(NotSupportedException))]
    [InlineData(typeof(System.Reflection.TargetException))]
    public void ARecordableFailureInAnEventHandler_IsRecordedAsALoggerError(Type exceptionType)
    {
        using LoggerHarness harness = new();
        FlakyEnumerable properties = new(Array.Empty<object>(), () => Failure(exceptionType), int.MaxValue);

        harness.Raise(MsBuildEvents.EvaluationFinished(properties, items: null), MsBuildEvents.Context(projectContextId: 1));
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(
            [$"ProjectEvaluationFinishedEventArgs: {exceptionType.Name}: boom"],
            [.. record.LoggerErrors]);
    }

    // #1282, opus batch 92985711 minor 3: the message of a recorded failure can quote the project's words; the record
    // keeps it raw, and the reader, its one sink, shows it neutralised once.
    [Theory]
    [InlineData("bad path '/w/A\nSY-FAKE: forged'", "bad path '/w/A\\u000ASY-FAKE: forged'")]
    [InlineData("a`b\\c\r", "a\\u0060b\\\\c\\u000D")]
    [InlineData("bidi \u202E\u2029", "bidi \\u202E\\u2029")]
    public void ARecordedFailure_IsRecordedRaw_AndShownNeutralisedOnceByTheReader(string message, string shown)
    {
        using LoggerHarness harness = new();

        harness.RaiseEvaluationWhosePropertiesThrow(() => new NotSupportedException(message));

        Assert.Equal(
            [HandlerFailure + message],
            [.. harness.ShutdownAndRead().LoggerErrors]);
        Assert.Equal(
            [LoggerHarness.Shown(HandlerFailure + shown)],
            harness.ShownLoggerErrors());
    }

    // #1282, opus batch 92985711 minor 3: an overlong message reaches the record whole and raw; the reader shows its
    // first 400 characters, marked as cut, neutralised once: no raw line break, no doubled escape.
    [Fact]
    public void ARecordedFailureWithAnOverlongMessage_IsRecordedWhole_AndShownCutThenNeutralised()
    {
        string message = string.Concat(Enumerable.Repeat("m\n", 3_000));
        using LoggerHarness harness = new();

        harness.RaiseEvaluationWhosePropertiesThrow(() => new NotSupportedException(message));

        string error = HandlerFailure + message;
        Assert.Equal([error], [.. harness.ShutdownAndRead().LoggerErrors]);
        string shown = Assert.Single(harness.ShownLoggerErrors());
        Assert.DoesNotContain('\n', shown);
        Assert.Equal(LoggerHarness.Shown(error[..400].Replace("\n", "\\u000A", StringComparison.Ordinal) + " [cut]"), shown);
    }

    [Theory]
    [InlineData(typeof(FormatException))]
    [InlineData(typeof(OverflowException))]
    [InlineData(typeof(IOException))]
    public void AnUnrecordableFailureInAnEventHandler_EscapesToMsBuild(Type exceptionType)
    {
        using LoggerHarness harness = new();
        FlakyEnumerable properties = new(Array.Empty<object>(), () => Failure(exceptionType), int.MaxValue);

        Exception thrown = Assert.ThrowsAny<Exception>(
            () => harness.Raise(MsBuildEvents.EvaluationFinished(properties, items: null), MsBuildEvents.Context(projectContextId: 1)));

        Assert.IsType(exceptionType, thrown);
    }

    [Fact]
    public void EventsAfterShutdown_AreIgnored()
    {
        using LoggerHarness harness = new();
        BuildEvidence record = harness.ShutdownAndRead();

        harness.Raise(new BuildFinishedEventArgs(string.Empty, string.Empty, succeeded: true), context: null);
        harness.Raise(MsBuildEvents.Error("CS1", "a.cs", 1, 1, "late"), context: null);

        Assert.False(record.Succeeded);
        Assert.Empty(record.Diagnostics);
        Assert.False(harness.ReadRecord().Succeeded);
    }

    private static Exception Failure(Type exceptionType)
        => (Exception)Activator.CreateInstance(exceptionType, "boom")!;
}
