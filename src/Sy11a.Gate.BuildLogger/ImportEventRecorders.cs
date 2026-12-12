using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger;

// The one front Sy11aBuildLogger sees for the import events: the skips the
// sandbox's closed tmpfs hid (SkippedImportRecorder, #482) and the successful
// imports of every evaluation (ImportListRecorder, #1246 ruling 1). It keeps
// the logger inside its class-coupling budget (SYA0103): the logger names
// this type, not the two recorders. Every method is called while the logger
// holds its state lock.
internal sealed class ImportEventRecorders
{
    private readonly SkippedImportRecorder _skippedImports;
    private readonly ImportListRecorder _importLists;

    internal ImportEventRecorders(List<string> loggerErrors)
    {
        _skippedImports = new SkippedImportRecorder(loggerErrors);
        _importLists = new ImportListRecorder(loggerErrors);
    }

    // Feeds one event to the recorders: the skip recorder only when the build
    // is sandboxed (`;skippedImports`), the import lists on every run.
    internal void Record(BuildEventArgs e, bool recordSkippedImports)
    {
        if (recordSkippedImports)
        {
            _skippedImports.Record(e);
        }

        _importLists.Record(e);
    }

    // One Parameters part the logger itself does not know: the skip
    // recorder reads the host's closed mounts from it (#1473,
    // BuildLoggerClosedMounts); any other part is ignored, as before.
    internal void ReadParameter(string part) => _skippedImports.ReadParameter(part);

    // The evidence with the recorded skips attached.
    internal BuildEvidence AttachSkippedImports(BuildEvidence evidence) => _skippedImports.AttachTo(evidence);

    // The imports of one evaluation, in event order, each with the file,
    // line and column of its `<Import>` element (schema v6).
    internal IReadOnlyList<BuildEvidenceImport> ImportsOf(int evaluationId) => _importLists.For(evaluationId);

    // Assembles the project entry row, imports included (schema v6). The
    // row is finished here, inside the import facade, because the logger
    // sits at its class-coupling budget (SYA0103) - the import row type
    // that the list carries must not enter it - which is the same reason
    // this facade shields the two recorders. Every argument's type is one
    // the logger already couples to.
    internal BuildEvidenceProject ProjectEntry(
        string projectPath,
        string targetFramework,
        IReadOnlyDictionary<string, string> properties,
        IReadOnlyList<BuildEvidenceItem> packageReferences,
        IReadOnlyList<BuildEvidenceTask> tasks,
        int propertiesEvaluationId,
        bool? msBuildBinPathAgrees)
    {
        return new BuildEvidenceProject(
            ProjectPath: projectPath,
            TargetFramework: targetFramework,
            Properties: properties,
            PackageReferences: packageReferences,
            Tasks: tasks,
            Imports: _importLists.For(propertiesEvaluationId),
            MsBuildBinPathAgrees: msBuildBinPathAgrees);
    }
}
