using System.Globalization;
using System.Text;
using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

// #482: the logger records the imports the sandbox tmpfs hid, once each, and fails closed on a skip text it does not know.
public sealed class SkippedImportRecorderTests
{
    private const string Importer = "/work/App/App.csproj";
    internal const string Hidden = "/tmp/shared/policy.props";

    internal static string SkipText(string path, int line = 4, int column = 3)
        => string.Create(CultureInfo.InvariantCulture, $"Project \"{path}\" was not imported by \"{Importer}\" at ({line},{column}), due to false condition; (Exists('{path}')) was evaluated as (Exists('{path}')).");

    private static ProjectImportedEventArgs Skipped(string message) => new(4, 3, message);

    private static BuildEvidence Run(params BuildEventArgs[] events) => RunWith(";skippedImports", events);

    // `flags` follows the record path in Parameters: a sandboxed dotnet build passes ";hashInputs;skippedImports", a binlog replay passes nothing.
    private static BuildEvidence RunWith(string flags, params BuildEventArgs[] events)
    {
        using LoggerHarness harness = new(flags);
        foreach (BuildEventArgs e in events)
        {
            harness.Raise(e, MsBuildEvents.Context(projectContextId: 1));
        }

        return harness.ShutdownAndRead();
    }

    [Fact]
    public void ASkippedImportUnderTmp_IsRecordedOnce_EvenWhenRaisedTwice()
    {
        BuildEvidence record = Run(Skipped(SkipText(Hidden)), Skipped(SkipText(Hidden)));

        Assert.Empty(record.LoggerErrors);
        BuildEvidenceSkippedImport import = Assert.Single(record.SkippedImports);
        Assert.Equal(("FalseCondition", Importer, 4, 3, Hidden), (import.Kind, import.ImportingFile, import.Line, import.Column, import.Path));
    }

    [Fact]
    public void TheSamePathAtAnotherLocation_IsAnotherRecord()
    {
        BuildEvidence record = Run(Skipped(SkipText(Hidden, line: 4)), Skipped(SkipText(Hidden, line: 9)));

        Assert.Equal([4, 9], [.. record.SkippedImports.Select(static i => i.Line)]);
    }

    [Fact]
    public void ASkippedImportOutsideTheTmpfsMounts_IsNotRecorded()
    {
        BuildEvidence record = Run(Skipped(SkipText("/work/shared/policy.props")), Skipped(SkipText("/var/tmp/policy.props")));

        Assert.Empty(record.LoggerErrors);
        Assert.Empty(record.SkippedImports);
    }

    // #1473 (PR #1484 review minor 4): the host hands the logger the mounts the sandbox closes beyond /tmp and /run - inside
    // the sandbox a host TMPDIR under $HOME or another closed root is unknown to it - as `closedMount=<base64 path>` parts.
    private static string ClosedMount(string path) => ";closedMount=" + Convert.ToBase64String(Encoding.UTF8.GetBytes(path));

    // A skip under a handed mount is recorded; one beside it (a lookalike prefix) is not; a mount handed twice, or one the
    // logger knows already, records its skip once.
    [Fact]
    public void ASkipUnderAClosedMountTheHostHandsOver_IsRecorded()
    {
        BuildEvidence record = RunWith(
            ";skippedImports" + ClosedMount("/x/closed") + ClosedMount("/x/closed") + ClosedMount("/tmp"),
            Skipped(SkipText("/x/closed/a.props")),
            Skipped(SkipText("/x/closedx/a.props")),
            Skipped(SkipText(Hidden)));

        Assert.Empty(record.LoggerErrors);
        Assert.Equal(["/x/closed/a.props", Hidden], [.. record.SkippedImports.Select(static import => import.Path)], StringComparer.Ordinal);
    }

    // A closedMount part that is not base64, or names no absolute path, is a logger error - a mount silently lost would leave
    // an import its tmpfs hid unrecorded.
    [Theory]
    [InlineData("closedMount=!!!")]
    [InlineData("closedMount=cmVsYXRpdmUvcGF0aA==")]
    public void AClosedMountPartTheLoggerCannotRead_IsALoggerError(string part)
    {
        BuildEvidence record = RunWith(";skippedImports;" + part);

        Assert.Equal([$"a closed-mount logger parameter the gate cannot read: '{part}'"], record.LoggerErrors, StringComparer.Ordinal);
    }

    [Fact]
    public void ASkipTextTheParserDoesNotKnow_IsALoggerError_AndNothingIsRecorded()
    {
        BuildEvidence record = Run(Skipped($"Project \"{Hidden}\" was not imported by \"{Importer}\" at (1,1), due to a new reason."));

        string error = Assert.Single(record.LoggerErrors);
        Assert.Contains("does not recognise", error, StringComparison.Ordinal);
        Assert.Contains("due to a new reason.", error, StringComparison.Ordinal);
        Assert.Empty(record.SkippedImports);
    }

    // #1282, opus batch 92985711 minor 3: the unrecognised skip text quotes the project's paths; the record keeps it raw,
    // and the reader, its one sink, shows it neutralised once (a newline as \u000A, never \\u000A).
    [Fact]
    public void AnUnrecognisedSkipText_IsRecordedRaw_AndShownNeutralisedOnceByTheReader()
    {
        string text = $"Project \"/tmp/a\nSY-FAKE: forged`\\x\" was not imported by \"{Importer}\" at (1,1), due to a\u202Enew reason.";
        using LoggerHarness harness = new(";skippedImports");
        harness.Raise(Skipped(text), MsBuildEvents.Context(projectContextId: 1));

        Assert.Equal([$"an import-skipped message the gate does not recognise: '{text}'"], harness.ShutdownAndRead().LoggerErrors);
        Assert.Equal(
            [LoggerHarness.Shown($"an import-skipped message the gate does not recognise: 'Project \"/tmp/a\\u000ASY-FAKE: forged\\u0060\\\\x\" was not imported by \"{Importer}\" at (1,1), due to a\\u202Enew reason.'")],
            harness.ShownLoggerErrors());
    }

    // #1282: an overlong unrecognised text is cut to its first 300 characters in the record, kept raw there; the reader
    // shows the cut text neutralised once: no raw line break, no doubled escape.
    [Fact]
    public void AnOverlongUnrecognisedSkipText_IsCutRaw_ThenShownNeutralisedOnceByTheReader()
    {
        string text = $"Project \"{Hidden}\" was not imported by \"{Importer}\" at (1,1), due to " + string.Concat(Enumerable.Repeat("a\n", 500));
        using LoggerHarness harness = new(";skippedImports");
        harness.Raise(Skipped(text), MsBuildEvents.Context(projectContextId: 1));

        Assert.Equal([$"an import-skipped message the gate does not recognise: '{text[..300]}'"], harness.ShutdownAndRead().LoggerErrors);
        string shown = Assert.Single(harness.ShownLoggerErrors());
        Assert.DoesNotContain('\n', shown);
        string kept = text[..300].Replace("\n", "\\u000A", StringComparison.Ordinal);
        Assert.Equal(LoggerHarness.Shown($"an import-skipped message the gate does not recognise: '{kept}'"), shown);
    }

    [Fact]
    public void ASuccessfulImport_RecordsNothing()
    {
        ProjectImportedEventArgs imported = new(4, 3, $"Importing project \"{Hidden}\" into project \"{Importer}\" at (4,3).") { ImportedProjectFile = Hidden };

        BuildEvidence record = Run(imported);

        Assert.Empty(record.LoggerErrors);
        Assert.Empty(record.SkippedImports);
    }

    [Fact]
    public void AMissingFileSkipWithANonNullImportedProjectFile_IsStillRecorded()
    {
        ProjectImportedEventArgs missing = new(4, 3, $"Project \"{Hidden}\" was not imported by \"{Importer}\" at (4,3), due to the file not existing.") { ImportedProjectFile = Hidden };

        BuildEvidence record = Run(missing);

        Assert.Empty(record.LoggerErrors);
        BuildEvidenceSkippedImport import = Assert.Single(record.SkippedImports);
        Assert.Equal(("MissingFile", Importer, 4, 3, Hidden), (import.Kind, import.ImportingFile, import.Line, import.Column, import.Path));
    }

    [Fact]
    public void AnUnknownMessageRaisedTwice_IsOneLoggerError()
    {
        BuildEvidence record = Run(Skipped("something new happened"), Skipped("something new happened"));

        string error = Assert.Single(record.LoggerErrors);
        Assert.Contains("something new happened", error, StringComparison.Ordinal);
    }

    [Fact]
    public void TwentyFiveDistinctUnknownMessages_AreTwentyErrorsAndOneMoreLine()
    {
        BuildEvidence record = Run([.. Enumerable.Range(0, 25).Select(static i => Skipped(string.Create(CultureInfo.InvariantCulture, $"unknown message {i}")))]);

        Assert.Equal(21, record.LoggerErrors.Count);
        Assert.Equal(20, record.LoggerErrors.Count(static e => e.Contains("unknown message", StringComparison.Ordinal)));
        Assert.Equal(1, record.LoggerErrors.Count(static e => e.Contains("more import-skipped messages the gate does not recognise", StringComparison.Ordinal)));
        Assert.Empty(record.SkippedImports);
    }

    [Fact]
    public void ARecordWithSkippedImports_WritesSchemaVersion6()
    {
        BuildEvidence record = Run(Skipped(SkipText(Hidden)));

        // #1246 ruling 1: v5 added each project's evaluated imports; v6 (#1285) adds each import's origin.
        // The skipped imports stay as v4 wrote them.
        Assert.Equal(6, record.SchemaVersion);
    }

    // Only a sandboxed dotnet build asks for the recording; every other run leaves the recorder idle.
    [Theory]
    [InlineData(";ignored")]
    [InlineData(";hashInputs")]
    [InlineData("")]
    public void WithoutTheSkippedImportsFlag_NothingIsRecordedAndNoLoggerErrorIsAdded(string flags)
    {
        BuildEvidence record = RunWith(
            flags,
            Skipped(SkipText(Hidden)),
            Skipped("something new happened"),
            Skipped($"Project \"{Hidden}\" was not imported by \"{Importer}\" at (1,1), due to a new reason."));

        Assert.Empty(record.LoggerErrors);
        Assert.Empty(record.SkippedImports);
    }

    [Fact]
    public void WithHashInputsAndSkippedImports_BothFlagsWork()
    {
        BuildEvidence record = RunWith(";hashInputs;skippedImports", Skipped(SkipText(Hidden)));

        Assert.Empty(record.LoggerErrors);
        _ = Assert.Single(record.SkippedImports);
    }

    [Fact]
    public void WithTheFlag_AnUnknownSkipMessageIsStillALoggerError()
    {
        BuildEvidence record = RunWith(";skippedImports", Skipped("something new happened"));

        _ = Assert.Single(record.LoggerErrors);
    }

    // The binlog replay sets Parameters to the record path alone, so it never records skipped imports.
    [Fact]
    public void AReplayLogger_WithTheRecordPathAsItsOnlyParameter_RecordsNothing()
    {
        BuildEvidence record = RunWith(string.Empty, Skipped(SkipText(Hidden)), Skipped("something new happened"));

        Assert.Empty(record.LoggerErrors);
        Assert.Empty(record.SkippedImports);
    }
}
