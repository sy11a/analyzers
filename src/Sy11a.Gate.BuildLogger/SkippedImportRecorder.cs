using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger;

// Records the `<Import>` elements the sandbox's closed tmpfs hid (#482,
// decision 0009) for the build record. Moved out of Sy11aBuildLogger for
// its class-coupling budget (issue #482); the logger sees one `Record` call
// per event and one `AttachTo` call when it writes the evidence.
//
// Every method is called while the logger holds its state lock, so the two
// collections below need no lock of their own.
internal sealed class SkippedImportRecorder
{
    // The logger's own error list, shared by reference: an unrecognised skip
    // message is a logger error there, not a new sink here.
    private readonly List<string> _loggerErrors;

    // The skips in event order. MSBuild evaluates every project once per TFM,
    // so the same `<Import>` is reported over and over: the key set keeps
    // the first occurrence of an (importer, line, column, path) tuple
    // only, whatever kind the parser gave it.
    private readonly List<BuildEvidenceSkippedImport> _records = [];
    private readonly HashSet<(string ImportingFile, int Line, int Column, string Path)> _keys = [];

    // Distinct import-skipped messages the parser does not recognise, in
    // insertion order. A record may receive dozens of distinct unknown
    // messages per evaluation, and the gate must fail closed without
    // drowning the report - every distinct message is added once (a repeat
    // is silently dropped) and at most `MaxUnrecognisedMessages` distinct
    // messages are added; the next distinct message past the cap adds the
    // single trailing "... more import-skipped messages the gate does not
    // recognise" error and no further messages are appended after that.
    private readonly HashSet<string> _seenUnrecognised = [with(StringComparer.Ordinal)];
    private bool _moreErrorAdded;

    private const int MaxUnrecognisedMessages = 20;

    // #1473 (PR #1484 review minor 4): the mounts the sandbox closed. The
    // logger's own view first - BuildSandboxArguments.ClosedMounts of the
    // $HOME this process started with, read here, before any project code
    // can change the process environment - then each mount the host handed
    // over in Parameters (ReadParameter, BuildLoggerClosedMounts): inside the
    // sandbox TMPDIR is /tmp, so a host TMPDIR under $HOME outside ~/.cache,
    // or another closed root of the plan, is known only to the host.
    private readonly List<string> _closedMounts;

    internal SkippedImportRecorder(List<string> loggerErrors)
    {
        _loggerErrors = loggerErrors;
        _closedMounts = [.. BuildSandboxArguments.ClosedMounts(Environment.GetEnvironmentVariable("HOME"))];
    }

    // One Parameters part: a closedMount part adds its mount; one the
    // logger cannot read is a logger error (fail closed: a mount silently
    // lost would leave an import its tmpfs hid unrecorded); any other part
    // is not the recorder's.
    internal void ReadParameter(string part)
    {
        if (!BuildLoggerClosedMounts.TryRead(part, out string? mount))
        {
            return;
        }

        if (mount is null)
        {
            _loggerErrors.Add($"a closed-mount logger parameter the gate cannot read: '{Excerpt(part, 300)}'");
            return;
        }

        if (_closedMounts.Contains(mount, StringComparer.Ordinal))
        {
            return;
        }

        _closedMounts.Add(mount);
    }

    // Routes every `ProjectImportedEventArgs` to the parser, regardless of
    // `ImportedProjectFile`: MSBuild sets that field to non-null for the
    // `MissingFile`, `EmptyFile`, `InvalidFile` and
    // `ExpressionEvaluatedToEmpty` skips (the path it TRIED) and to null for
    // the rest, so the older `ImportedProjectFile: null` filter missed the
    // four named above. A successful import has a different message text
    // (`Importing project "..."`) and is dropped here without ever reaching
    // the parser; every other import event is the parser's responsibility.
    internal void Record(BuildEventArgs e)
    {
        if (e is not ProjectImportedEventArgs imported)
        {
            return;
        }

        // `Message` is non-null on every well-formed MSBuild event but the
        // contract does not forbid null, so be defensive: a null message is
        // an "unrecognised" text that the parser would reject anyway.
        string message = imported.Message ?? string.Empty;
        if (message.StartsWith("Importing project \"", StringComparison.Ordinal))
        {
            return;
        }

        if (!SkippedImportParser.TryParse(message, out SkippedImport? import))
        {
            RecordUnrecognised(message);
            return;
        }

        foreach (string path in SkippedImportParser.UnderTmpfs(import.Candidates, _closedMounts))
        {
            Add(import, path);
        }
    }

    // Records a distinct unrecognised message once, capped, with a single
    // trailing marker. See `_seenUnrecognised` above for the rationale; this
    // method is called while the logger holds its state lock.
    private void RecordUnrecognised(string message)
    {
        if (!_seenUnrecognised.Add(message))
        {
            return;
        }

        if (_seenUnrecognised.Count > MaxUnrecognisedMessages)
        {
            if (!_moreErrorAdded)
            {
                _loggerErrors.Add("... more import-skipped messages the gate does not recognise");
                _moreErrorAdded = true;
            }
            return;
        }

        // The quoted message is the repository's own text: the record
        // keeps it raw (bounded by the excerpt below), and the reader
        // neutralises it at its one sink (#1246, opus batch 92985711
        // minor 3).
        _loggerErrors.Add(
            $"an import-skipped message the gate does not recognise: '{Excerpt(message, 300)}'");
    }

    // Hands the recorded skips to the evidence. The record is built as a
    // `with` expression here so that Sy11aBuildLogger never names the row
    // type: it passes the record it built and gets the finished one back.
    internal BuildEvidence AttachTo(BuildEvidence evidence) => evidence with { SkippedImports = [.. _records] };

    // One record row per (importer, line, column, path): the same import is
    // reported once per evaluation, and the record wants the skip, not the
    // count of evaluations.
    private void Add(SkippedImport import, string path)
    {
        if (!_keys.Add((import.ImportingFile, import.Line, import.Column, path)))
        {
            return;
        }

        _records.Add(new BuildEvidenceSkippedImport(
            import.Kind.ToString(), import.ImportingFile, import.Line, import.Column, path));
    }

    // The quoted message in a logger error is bounded: an MSBuild condition
    // can carry any text at all, and the record must not grow with it.
    private static string Excerpt(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..maxLength];
}