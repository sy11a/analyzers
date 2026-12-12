using System.Globalization;
using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger;

// Records, per evaluation id, the files an evaluation imported (#1246
// ruling 1, schema v5): the lint anchors its build-file findings at the
// in-repository files a project really imported, not only at the ones its
// directory walk happens to find. Since schema v6 (T2b) each entry also
// carries the importing file and the line and column of its `<Import>`
// element (the event's ProjectFile, LineNumber, ColumnNumber), so a
// finding whose imported file cannot hold it anchors at the element that
// pulled the file in. Kept out of Sy11aBuildLogger for its
// class-coupling budget, as SkippedImportRecorder is; the logger sees one
// `Record` call per event and one `For` call per project entry.
//
// Only the structured fields of the event are read, never its message text:
// an unsandboxed build is not pinned to English. MSBuild raises the events
// only when the build's environment carries MSBUILDLOGIMPORTS=1 (the binary
// logger turns them on by itself); the lint sets it on every build and treats
// an entry with a compile and no import as a tool problem.
//
// Every method is called while the logger holds its state lock, so the
// collections below need no lock of their own.
internal sealed class ImportListRecorder
{
    // The most imports one evaluation records. A real evaluation imports a
    // few hundred files; past the cap the list would no longer be the whole
    // list, so the logger reports an error rather than cutting it silently.
    internal const int MaxImportsPerEvaluation = 10_000;

    // The logger's own error list, shared by reference.
    private readonly List<string> _loggerErrors;

    private readonly Dictionary<int, EvaluationImports> _byEvaluation = [];

    internal ImportListRecorder(List<string> loggerErrors) => _loggerErrors = loggerErrors;

    // Records a successful import: a ProjectImportedEventArgs that MSBuild
    // did not ignore (a false condition, a missing or empty file are ignored
    // imports) and that names the imported file. Every other event is left
    // alone. The same file reported twice by one evaluation is listed once,
    // in the order of its first report. The structured fields are read only
    // (the event's ProjectFile / LineNumber / ColumnNumber included, never
    // its message text): a location MSBuild could not name stays 0 / empty,
    // and the lint's anchor walk falls back rather than trusting it.
    internal void Record(BuildEventArgs e)
    {
        if (e is not ProjectImportedEventArgs { ImportIgnored: false, ImportedProjectFile: { Length: > 0 } path } imported)
        {
            return;
        }

        int evaluationId = imported.BuildEventContext?.EvaluationId ?? BuildEventContext.InvalidEvaluationId;
        if (evaluationId == BuildEventContext.InvalidEvaluationId)
        {
            return;
        }

        if (!_byEvaluation.TryGetValue(evaluationId, out EvaluationImports? imports))
        {
            imports = new EvaluationImports();
            _byEvaluation[evaluationId] = imports;
        }

        if (imports.Overflowed || imports.Seen.Contains(path))
        {
            return;
        }

        if (imports.Imports.Count >= MaxImportsPerEvaluation)
        {
            imports.Overflowed = true;
            _loggerErrors.Add(
                $"evaluation {evaluationId.ToString(CultureInfo.InvariantCulture)} imported more than {MaxImportsPerEvaluation.ToString(CultureInfo.InvariantCulture)} files; the record cannot list them all");
            return;
        }

        _ = imports.Seen.Add(path);
        imports.Imports.Add(new BuildEvidenceImport(
            path,
            imported.ProjectFile ?? string.Empty,
            imported.LineNumber,
            imported.ColumnNumber));
    }

    // The imports of one evaluation, in event order; empty when the
    // evaluation recorded none (the import events were off).
    internal IReadOnlyList<BuildEvidenceImport> For(int evaluationId)
    {
        return _byEvaluation.TryGetValue(evaluationId, out EvaluationImports? imports)
            ? [.. imports.Imports]
            : [];
    }

    private sealed class EvaluationImports
    {
        public List<BuildEvidenceImport> Imports { get; } = [];

        public HashSet<string> Seen { get; } = [with(StringComparer.Ordinal)];

        public bool Overflowed { get; set; }
    }
}
