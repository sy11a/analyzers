using System.Collections;
using System.Globalization;
using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger;

// The build logger of plan 0001 M7 (T71), loaded with
// -logger:Sy11a.Gate.BuildLogger.Sy11aBuildLogger,<dll>;<record path>[;flags].
// Parameters is `<record path>` followed by optional flag parts, one per `;`.
// Two flags today:
//   - `hashInputs`: drives CompileInputHashes (issue #478). Only the live
//     build passes it - a binlog replay runs after the build, and the
//     hashed files are gone.
//   - `skippedImports`: enables SkippedImportRecorder (issue #482). Only a
//     sandboxed dotnet build passes it - the closed tmpfs is what creates
//     the hidden paths the check is meant to catch. msbuild mode is never
//     sandboxed (the replay sets Parameters to the record path alone);
//     Windows and unsupported-platform dotnet builds are never sandboxed
//     either, so their builds omit the flag and the recorder stays idle,
//     keeping an unsandboxed run from becoming a false exit-2 on a
//     localised import message the parser cannot read.
// After them, on sandboxed builds, one `closedMount=<base64 path>` part per
// mount the sandbox closes beyond /tmp and /run (#1473,
// BuildLoggerClosedMounts): the skip recorder judges "hidden by a tmpfs"
// against them too. Any other part is ignored.
// Independent of the flags, ImportListRecorder records the successful
// imports of every evaluation (#1246 ruling 1, schema v5; each entry also
// names the importing file and the line and column of its `<Import>`
// element since schema v6) from the structured event fields only, and each
// project entry carries the list of the evaluation that supplied its
// properties. The lint sets MSBUILDLOGIMPORTS=1 on every build so the
// import events are raised.
//
// The logger runs inside the `dotnet build` process the tool starts, so nothing the
// project runs can write or rewrite the record. It asks for evaluation properties and
// items (IEventSource4) and task inputs (IEventSource3); the build's environment must
// carry MSBUILDLOGTASKINPUTS=1 or no task inputs are logged at all (lab 1 of M7).
//
// Events are joined by BuildEventContext ids: ProjectStarted maps
// ProjectContextId → project file + TargetFramework global property, TargetStarted
// maps (ProjectContextId, TargetId) → target name, TaskStarted maps
// (ProjectContextId, TargetId, TaskId) → the recorded TaskRecord. TaskCommandLine
// and TaskParameter events carry the same context, so they are looked up by the same
// triple. Many events carry only a BuildEventContext, so the joins are the only way
// to attribute them. The events arrive through AnyEventRaised (the evaluation events
// have no dedicated event on IEventSource), as the M7 lab logger verified on this
// SDK.
//
// No exception ever leaves the event handler: a failing dispatch records the failure
// in the record's loggerErrors, and BuildEvidenceReader reports it as a tool problem.
// MSBuild may call the handler concurrently (one node per worker), so all state is
// guarded by one lock.
//
// The residual - an `Exec` script or an inline task that runs the compiler
// indirectly - is out of reach for a logger.
public sealed class Sy11aBuildLogger : ILogger
{
    private readonly Lock _stateLock = new();
    private readonly Dictionary<int, ProjectContext> _contexts = [];
    // Project context ids the logger cannot attribute work to, with the reason:
    // .metaproj / .sln* entries and MSBuildIsRestoring=true ones (fix 3, security
    // review). A Csc task whose context is in this set, or unknown, is recorded as
    // a logger error so the record fails closed.
    private readonly Dictionary<int, string> _ignoredContexts = [];
    // Every context's parent id, including ignored ones. The parent of a context
    // whose ProjectStarted had no parent is BuildEventContext.InvalidProjectContextId
    // (the root). Used only by ResolveOuterConfiguration to walk parent chains.
    private readonly Dictionary<int, int> _parentContextId = [];
    // .metaproj and .sln* entries are traversal waysites on the parent chain:
    // a project whose parent chain reaches the root only through these is still
    // entry-level. Restore contexts are NOT traversal - they sit on a separate
    // parent chain whose root is the restore root, so a build-phase project
    // reached only through restore would not be entry-level.
    private readonly HashSet<int> _traversalContexts = [];
    private readonly Dictionary<(int ProjectContextId, int TargetId), string> _targets = [];
    private readonly Dictionary<(int ProjectContextId, int TargetId, int TaskId), TaskRecord> _tasks = [];
    // Tasks the logger already rejected as a Csc that did not run in a recorded
    // context (FailClosedOnUnrecordedCsc) or as a compiler task under another
    // name (RecordForeignCompilerTask). HandleTaskCommandLine uses this set to
    // skip the second loggerError the same task would otherwise add.
    private readonly HashSet<(int ProjectContextId, int TargetId, int TaskId)> _rejectedCompilerTasks = [];
    private readonly Dictionary<int, EvaluationRecord> _evaluationsById = [];
    // Pending diagnostics: the project's Configuration is resolved by BuildRecord
    // from the project's evaluated value, the global property, or "", because
    // the evaluation that yields the Configuration can arrive after the
    // diagnostic. ProjectPath, TargetFramework and TaskName are resolved at
    // event time: HandleTaskFinished removes the task from _tasks, so a
    // deferred TaskName resolution at shutdown would see "" for every Csc
    // diagnostic and EvidenceCrossCheck would lose them.
    private readonly List<PendingDiagnostic> _pendingDiagnostics = [];
    private readonly List<string> _loggerErrors = [];
    // The recorders of the import events (ImportEventRecorders): the
    // imports the sandbox's closed tmpfs hid (#482, decision 0009), handed to
    // the evidence in BuildRecord and only fed when `_recordSkippedImports`
    // is set (sandboxed dotnet build), and the successful imports per
    // evaluation (#1246 ruling 1), fed on every run, sandboxed or not.
    private readonly ImportEventRecorders _importRecorders;
    private bool _succeeded;
    private bool _shutdown;
    // True when Parameters carried `;hashInputs` after the record path.
    private bool _hashInputs;
    // True when Parameters carried `;skippedImports` after the record path.
    // #482: skipped-import recording is only meaningful when the sandbox hid
    // paths; msbuild mode is never sandboxed, so the binlog replay's
    // Parameters (the record path only) never sets this flag and the
    // recorder is never fed. Unsandboxed dotnet runs also leave it false,
    // keeping import messages off the fail-closed path.
    private bool _recordSkippedImports;
    private string _recordPath = string.Empty;

    public Sy11aBuildLogger() => _importRecorders = new ImportEventRecorders(_loggerErrors);

    public LoggerVerbosity Verbosity { get; set; } = LoggerVerbosity.Quiet;

    public string? Parameters { get; set; }

    public void Initialize(IEventSource eventSource)
    {
        ArgumentNullException.ThrowIfNull(eventSource);

        // Lab 1 of M7: IncludeTaskInputs and IncludeEvaluationPropertiesAndItems are
        // honoured only while Initialize runs; the build's environment decides whether
        // task inputs are logged at all.
        if (eventSource is IEventSource4 eventSource4)
        {
            eventSource4.IncludeEvaluationPropertiesAndItems();
        }

        if (eventSource is IEventSource3 eventSource3)
        {
            eventSource3.IncludeTaskInputs();
        }

        string? parameters = Parameters;
        if (string.IsNullOrWhiteSpace(parameters))
        {
            RecordLoggerError("Initialize", new InvalidOperationException("no record path was given"));
            return;
        }

        _recordPath = parameters.Split(';')[0].Trim();
        _hashInputs = false;
        _recordSkippedImports = false;
        foreach (string part in parameters.Split(';').Skip(1))
        {
            string trimmed = part.Trim();
            if (string.Equals(trimmed, "hashInputs", StringComparison.Ordinal))
            {
                _hashInputs = true;
            }
            else if (string.Equals(trimmed, "skippedImports", StringComparison.Ordinal))
            {
                _recordSkippedImports = true;
            }
            else
            {
                _importRecorders.ReadParameter(trimmed);
            }
        }

        eventSource.AnyEventRaised += (_, e) => OnAnyEvent(e);
    }

    public void Shutdown()
    {
        BuildEvidence evidence;
        lock (_stateLock)
        {
            _shutdown = true;
            evidence = BuildRecord();
        }

        if (_recordPath.Length is 0)
        {
            throw new LoggerException("sy11a build logger: no record path was given, no record was written");
        }

        try
        {
            EvidenceRecordWriter.WriteAtomic(evidence, _recordPath);
        }
        catch (Exception ex)
        {
            throw new LoggerException($"sy11a build logger: could not write the record '{_recordPath}': {ex.Message}", ex);
        }
    }

    private void OnAnyEvent(BuildEventArgs e)
    {
        try
        {
            lock (_stateLock)
            {
                if (_shutdown)
                {
                    return;
                }

                Dispatch(e);
            }
        }
        catch (Exception ex) when (RecordableExceptions.IsRecordable(ex))
        {
            RecordLoggerError(e.GetType().Name, ex);
        }
    }

    private void Dispatch(BuildEventArgs e)
    {
        // #482: every event passes through the skip recorder before the switch,
        // but only when the build is sandboxed (`;skippedImports` was carried
        // in Parameters). The record wants every `<Import>` the sandbox hid,
        // and no other event kind carries one. msbuild mode is never
        // sandboxed, so the binlog replay's Dispatch never reaches this
        // recorder and the replay's record keeps SkippedImports = [].
        // #1246 ruling 1: the successful imports are recorded on every run,
        // the binlog replay included, so every entry names the files its
        // evaluation imported.
        _importRecorders.Record(e, _recordSkippedImports);

        switch (e)
        {
            case ProjectStartedEventArgs projectStarted:
                {
                    HandleProjectStarted(projectStarted);
                    break;
                }

            case ProjectEvaluationFinishedEventArgs evaluationFinished:
                {
                    HandleProjectEvaluationFinished(evaluationFinished);
                    break;
                }

            case TargetStartedEventArgs targetStarted:
                {
                    HandleTargetStarted(targetStarted);
                    break;
                }

            case TargetFinishedEventArgs targetFinished:
                {
                    HandleTargetFinished(targetFinished);
                    break;
                }

            default:
                {
                    DispatchTaskOrBuildEvent(e);
                    break;
                }
        }
    }

    private void DispatchTaskOrBuildEvent(BuildEventArgs e)
    {
        switch (e)
        {
            case TaskStartedEventArgs taskStarted:
                {
                    HandleTaskStarted(taskStarted);
                    break;
                }

            case TaskFinishedEventArgs taskFinished:
                {
                    HandleTaskFinished(taskFinished);
                    break;
                }

            case TaskCommandLineEventArgs commandLine:
                {
                    HandleTaskCommandLine(commandLine);
                    break;
                }

            case TaskParameterEventArgs { Kind: TaskParameterMessageKind.TaskInput } parameters:
                {
                    HandleTaskParameter(parameters);
                    break;
                }

            case BuildErrorEventArgs or BuildWarningEventArgs:
                {
                    HandleDiagnostic(e);
                    break;
                }

            case BuildFinishedEventArgs finished:
                {
                    _succeeded = finished.Succeeded;
                    break;
                }
        }
    }

    private void HandleDiagnostic(BuildEventArgs e)
    {
        switch (e)
        {
            case BuildErrorEventArgs error:
                {
                    AddDiagnostic("error", error.Code, error.File, error.LineNumber, error.ColumnNumber,
                        error.Message, error.Subcategory, error.BuildEventContext);
                    break;
                }

            case BuildWarningEventArgs warning:
                {
                    AddDiagnostic("warning", warning.Code, warning.File, warning.LineNumber, warning.ColumnNumber,
                        warning.Message, warning.Subcategory, warning.BuildEventContext);
                    break;
                }
        }
    }

    // The TaskName for a context id is the task currently being executed in that context
    // (TaskRecord keyed by the triple in _tasks). Empty when the context is not tracked
    // (a metaproj, a restore context, or any diagnostic raised between tasks); the
    // SARIF cross-check compares only Csc diagnostics so an unattributed event stays
    // empty in the record.
    private string TaskNameOf(BuildEventContext? context)
    {
        if (context is null)
        {
            return string.Empty;
        }

        return _tasks.TryGetValue((context.ProjectContextId, context.TargetId, context.TaskId), out TaskRecord? task)
            ? task.TaskName
            : string.Empty;
    }

    private void HandleProjectStarted(ProjectStartedEventArgs e)
    {
        BuildEventContext? context = e.BuildEventContext;
        string? projectFile = e.ProjectFile;
        if (context is null || projectFile is null)
        {
            return;
        }

        // Record the parent for every context, including ignored ones: the entry-level
        // walk reads parentContextId[child] and steps up to the root.
        int parentContextId = e.ParentProjectBuildEventContext?.ProjectContextId ?? BuildEventContext.InvalidProjectContextId;
        _parentContextId[context.ProjectContextId] = parentContextId;

        // .metaproj and .sln* are ignored (a Csc task there is fail-closed, fix 3)
        // and traversal (ResolveOuterConfiguration steps through them). Restore
        // is ignored but not traversal (a project reached only through restore
        // would not be entry-level).
        if (projectFile.EndsWith(".metaproj", StringComparison.OrdinalIgnoreCase))
        {
            RecordTraversalContext(context.ProjectContextId, "metaproj context");
            return;
        }

        if (IsSolutionFile(projectFile))
        {
            RecordTraversalContext(context.ProjectContextId, "solution context");
            return;
        }

        if (IsRestorePhase(e))
        {
            _ignoredContexts[context.ProjectContextId] = "restore context";
            return;
        }

        _contexts[context.ProjectContextId] = new ProjectContext
        {
            ContextId = context.ProjectContextId,
            ParentContextId = parentContextId,
            ProjectPath = PathHelper.NormalizeAbsolute(projectFile),
            TargetFramework = TargetFrameworkOf(e) ?? string.Empty,
            GlobalConfiguration = GlobalConfigurationOf(e),
            EvaluationId = context.EvaluationId,
        };
    }

    // Records an ignored project context that participates in the parent-chain
    // walk of ResolveOuterConfiguration: .metaproj and solution files.
    private void RecordTraversalContext(int contextId, string reason)
    {
        _ignoredContexts[contextId] = reason;
        _traversalContexts.Add(contextId);
    }

    private static bool IsSolutionFile(string projectFile)
    {
        return projectFile.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            || projectFile.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
            || projectFile.EndsWith(".slnf", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRestorePhase(ProjectStartedEventArgs e)
    {
        if (e.GlobalProperties is not IEnumerable<KeyValuePair<string, string>> globalProperties)
        {
            return false;
        }

        foreach (KeyValuePair<string, string> entry in globalProperties)
        {
            if (string.Equals(entry.Key, "MSBuildIsRestoring", StringComparison.OrdinalIgnoreCase)
                && string.Equals(entry.Value, "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void HandleProjectEvaluationFinished(ProjectEvaluationFinishedEventArgs e)
    {
        int evaluationId = e.BuildEventContext?.EvaluationId ?? -1;
        if (evaluationId < 0)
        {
            return;
        }

        EvaluationRecord record = GetOrAdd(_evaluationsById, evaluationId);
        string projectName = ProjectNameFor(e.BuildEventContext);

        // In process, the evaluation's items and properties are the live item /
        // property collections of the project instance; MSBuild's logging service
        // delivers events on its own thread while the node keeps building, so a
        // naive enumeration throws InvalidOperationException ("Collection was
        // modified"). Snapshot each in a bounded retry - never return a partial
        // list as if it were complete. If every retry fails, record a
        // loggerErrors entry naming the project so the gate fails closed.
        Dictionary<string, string>? properties = EvaluationSnapshots.SnapshotPropertiesWithRetry(
            e.Properties, projectName, (ex, name, what) => RecordEvaluationSnapshotFailure(ex, name, what));
        if (properties is null)
        {
            return;
        }

        MergeMissing(record.Properties, properties);
        RecordMsBuildBinPathAgreement(record);

        List<BuildEvidenceItem>? references = EvaluationSnapshots.SnapshotPackageReferencesWithRetry(
            e.Items, projectName, (ex, name, what) => RecordEvaluationSnapshotFailure(ex, name, what));
        if (references is null)
        {
            return;
        }

        record.PackageReferences.AddRange(references);
    }

    // #923 (ruling of spec 0001, session 2026-10-27): MSBuildBinPath is a trust
    // path (NetCoreRoot is derived from it), so its link status is recorded at
    // build time, where the evaluated property is captured and under the same
    // `hashInputs` flag as the item-spec answers. First capture wins, like the
    // MergeMissing above; the answer itself and its fail-closed rules are
    // EvaluationRecord.CaptureMsBuildBinPathAgreement's.
    // Residual: unlike the item answers, this one is taken at evaluation and
    // NOT rechecked at TaskFinished - the property names the SDK the gate's
    // own trusted dotnet resolved, so a link swap there needs control of the
    // SDK install, not of anything the built repository reaches.
    private void RecordMsBuildBinPathAgreement(EvaluationRecord record)
    {
        if (!_hashInputs || record.MsBuildBinPathAgrees is not null)
        {
            return;
        }

        record.CaptureMsBuildBinPathAgreement();
    }

    private void HandleTargetStarted(TargetStartedEventArgs e)
    {
        BuildEventContext? context = e.BuildEventContext;
        if (context is null)
        {
            return;
        }

        _targets[(context.ProjectContextId, context.TargetId)] = e.TargetName ?? string.Empty;
    }

    private void HandleTargetFinished(TargetFinishedEventArgs e)
    {
        BuildEventContext? context = e.BuildEventContext;
        if (context is null)
        {
            return;
        }

        _ = _targets.Remove((context.ProjectContextId, context.TargetId));
    }

    private void HandleTaskStarted(TaskStartedEventArgs e)
    {
        BuildEventContext? context = e.BuildEventContext;
        string taskName = e.TaskName ?? string.Empty;
        string taskAssemblyLocation = e.TaskAssemblyLocation ?? string.Empty;

        // The Csc name check comes first (fix 3, security review): a project can
        // run Csc in a context the logger does not record (a metaproj, an
        // MSBuildIsRestoring=true context, or a context we never saw a
        // ProjectStarted for) and the compile would otherwise leave no evidence.
        // Such a Csc is recorded as a logger error so the record fails closed.
        // GenerateMSBuildEditorConfig* in such contexts is dropped silently, as
        // before.
        if (string.Equals(taskName, CompilerTaskClassifier.CscTaskName, StringComparison.OrdinalIgnoreCase))
        {
            FailClosedOnUnrecordedCsc(context, e);
            return;
        }

        // Compiler-relevant but not Csc (fix 4, security review): a task whose
        // assembly is the SDK's CodeAnalysis dll and whose name is not one of the
        // SDK's non-compiler tasks from that assembly is a Csc (or Vbc, or a
        // custom class) registered under another name. A project could build with
        // a different compiler and leave no evidence the lint expects, so the
        // record fails closed. The task is not recorded.
        if (CompilerTaskClassifier.IsCompilerRelevantTask(taskName, taskAssemblyLocation))
        {
            RecordForeignCompilerTask(context, taskName, taskAssemblyLocation);
            return;
        }

        // Everything else (GenerateMSBuildEditorConfig*): drop silently on missing
        // context or target, as before.
        if (context is null
            || !_contexts.TryGetValue(context.ProjectContextId, out ProjectContext? project)
            || !_targets.TryGetValue((context.ProjectContextId, context.TargetId), out string? targetName))
        {
            return;
        }

        if (!CompilerTaskClassifier.IsRecordedTask(taskName))
        {
            return;
        }

        AddTaskRecord(project, targetName, taskName, e, context);
    }

    // Records a Csc task whose project context or target the logger cannot
    // attribute, so the evidence is wrong and the record must be rejected: a
    // Csc that did not run in a recorded project context cannot be matched back
    // to any project, so the build's compile evidence is untrustworthy. Each
    // failure names the task, the reason, the project file when known, and the
    // context id (and target id for the unknown-target case).
    private void FailClosedOnUnrecordedCsc(BuildEventContext? context, TaskStartedEventArgs e)
    {
        if (context is null)
        {
            _loggerErrors.Add(
                $"task '{CompilerTaskClassifier.CscTaskName}' was not recorded: no BuildEventContext was supplied for the task");
            return;
        }

        _ = _rejectedCompilerTasks.Add((context.ProjectContextId, context.TargetId, context.TaskId));

        int projectContextId = context.ProjectContextId;
        string projectContextIdText = projectContextId.ToString(CultureInfo.InvariantCulture);
        int targetId = context.TargetId;
        string targetIdText = targetId.ToString(CultureInfo.InvariantCulture);

        if (_ignoredContexts.TryGetValue(projectContextId, out string? ignoredReason))
        {
            _loggerErrors.Add(
                $"task '{CompilerTaskClassifier.CscTaskName}' was not recorded: {ignoredReason} (project context id {projectContextIdText})");
            return;
        }

        if (!_contexts.TryGetValue(projectContextId, out ProjectContext? project))
        {
            _loggerErrors.Add(
                $"task '{CompilerTaskClassifier.CscTaskName}' was not recorded: unknown project context (project context id {projectContextIdText})");
            return;
        }

        if (!_targets.TryGetValue((projectContextId, targetId), out string? targetName))
        {
            _loggerErrors.Add(
                $"task '{CompilerTaskClassifier.CscTaskName}' was not recorded: unknown target (project context id {projectContextIdText}, project '{project.ProjectPath}', target id {targetIdText})");
            return;
        }

        AddTaskRecord(project, targetName, CompilerTaskClassifier.CscTaskName, e, context);
    }

    // Records a compiler task that is not named Csc but whose assembly is the SDK's
    // CodeAnalysis dll and whose name is not in the non-compiler allowlist (fix 4,
    // security review). The task is not recorded; the project file is named via
    // ProjectContextText when the project context is known.
    private void RecordForeignCompilerTask(BuildEventContext? context, string taskName, string taskAssemblyLocation)
    {
        string assembly = taskAssemblyLocation.Length is 0 ? "an unknown assembly" : taskAssemblyLocation;
        string projectInfo = ProjectContextText(context);

        if (context is not null)
        {
            _ = _rejectedCompilerTasks.Add((context.ProjectContextId, context.TargetId, context.TaskId));
        }

        // The words the error quotes (the task's name, its assembly, the
        // project it ran in) are the repository's own: the record keeps
        // them raw and the reader neutralises them at its one sink
        // (#1246, opus batch 92985711 minor 3).
        _loggerErrors.Add(
            $"task '{taskName}' from {assembly} is a compiler task under another name{projectInfo}");
    }

    private void AddTaskRecord(ProjectContext project, string targetName, string taskName,
        TaskStartedEventArgs e, BuildEventContext context)
    {
        CscInputRecord? cscInputs = null;
        if (_hashInputs && string.Equals(taskName, CompilerTaskClassifier.CscTaskName, StringComparison.OrdinalIgnoreCase))
        {
            string projectDirectory = Path.GetDirectoryName(project.ProjectPath) ?? string.Empty;
            // #923: the hashes and the link answers ride together under
            // `hashInputs` - only the live build records them.
            cscInputs = new CscInputRecord(projectDirectory);
        }

        TaskRecord record = new()
        {
            TaskName = taskName,
            TargetName = targetName,
            TaskAssemblyLocation = e.TaskAssemblyLocation ?? string.Empty,
            CscInputs = cscInputs,
        };
        project.Tasks.Add(record);
        _tasks[(context.ProjectContextId, context.TargetId, context.TaskId)] = record;
    }

    private void HandleTaskFinished(TaskFinishedEventArgs e)
    {
        BuildEventContext? context = e.BuildEventContext;
        if (context is null)
        {
            return;
        }

        (int ProjectContextId, int TargetId, int TaskId) key = (context.ProjectContextId, context.TargetId, context.TaskId);
        if (_tasks.TryGetValue(key, out TaskRecord? record))
        {
            // #923: the hashes first, then the link answers - an answer that
            // changed inside the compile window is stored false (do not
            // collapse), so the lint fails closed.
            record.CscInputs?.Recheck();
        }

        _ = _tasks.Remove(key);
    }

    private void HandleTaskCommandLine(TaskCommandLineEventArgs e)
    {
        string commandLine = e.CommandLine ?? string.Empty;
        BuildEventContext? context = e.BuildEventContext;

        // Every command line is checked for the compiler (fix 4, security review):
        // a project can run a tool task whose command line is the compiler, and
        // the compile would otherwise leave no evidence. A csc/dnx invocation that
        // does not belong to a recorded Csc task (the triple key) is a logger
        // error. Non-compiler command lines keep the old behaviour: recorded
        // only when a task is found by the triple. A compiler task the logger
        // already rejected on TaskStarted (a Csc that did not run in a recorded
        // context, or a compiler task under another name) skips the second
        // loggerError the same task would otherwise add.
        if (CompilerTaskClassifier.IsCompilerCommandLine(commandLine))
        {
            TaskRecord? task = TaskFor(context);
            if ((task is null || !string.Equals(task.TaskName, CompilerTaskClassifier.CscTaskName, StringComparison.OrdinalIgnoreCase))
                && !IsRejectedCompilerTask(context))
            {
                RecordUnrecordedCompilerCommandLine(context, commandLine);
                return;
            }

            task?.CommandLine ??= commandLine;

            return;
        }

        if (TaskFor(context) is not TaskRecord existing)
        {
            return;
        }

        existing.CommandLine ??= commandLine;
    }

    private void HandleTaskParameter(TaskParameterEventArgs e)
    {
        TaskRecord? task = TaskFor(e.BuildEventContext);
        if (task is null)
        {
            return;
        }

        string parameterName = e.ParameterName ?? string.Empty;
        if (CompilerTaskClassifier.IsEditorConfigTask(task.TaskName)
            && parameterName is not ("PropertyItems" or "MetadataItems" or "FileName"))
        {
            return;
        }

        List<BuildEvidenceItem> items = [];
        if (e.Items is IList loggedItems)
        {
            foreach (object logged in loggedItems)
            {
                if (logged is null)
                {
                    continue;
                }

                if (logged is ITaskItem taskItem)
                {
                    Dictionary<string, string> metadata = [with(StringComparer.Ordinal)];
                    foreach (DictionaryEntry entry in taskItem.CloneCustomMetadata())
                    {
                        if (entry.Key is string key)
                        {
                            metadata[key] = entry.Value as string ?? string.Empty;
                        }
                    }

                    items.Add(new BuildEvidenceItem(taskItem.ItemSpec, metadata));
                }
                else
                {
                    // Scalar task input forwarded from another node: it arrives as a
                    // string or another primitive, not as ITaskItem. Record its
                    // invariant string form as the item spec; the T72 checks compare
                    // compiler and error-log switches against this value.
                    items.Add(new BuildEvidenceItem(
                        Convert.ToString(logged, CultureInfo.InvariantCulture) ?? string.Empty,
                        new Dictionary<string, string>(StringComparer.Ordinal)));
                }
            }
        }

        // #923: one loop feeds both recorders - CscInputRecord.Add routes
        // each spec by parameter, hashed / recorded / both, as before.
        foreach (BuildEvidenceItem item in items)
        {
            task.CscInputs?.Add(task.TaskName, parameterName, item.Spec);
        }

        task.Inputs.Add(new BuildEvidenceTaskParameter(parameterName, items));
    }

    private void AddDiagnostic(string severity, string? code, string? file, int line, int column,
        string? message, string? subcategory, BuildEventContext? context)
    {
        // Per build rule: a diagnostic whose File is not a rooted path and whose
        // line and column are both 0 has no source location, i.e. ("", 0, 0); only
        // a rooted path is normalised. MSBuild fixes the location for diagnostics
        // raised without a source location to File = "<tool>" (e.g. "CSC" for the
        // compiler's CLSCompliant warning CA1014) and line = column = 0; the SARIF
        // cross-check would otherwise see a normalised "<cwd>/.../CSC" that
        // disagrees with SARIF's empty location. Treat that case as no location.
        string effectiveFile = file ?? string.Empty;
        if (!string.IsNullOrEmpty(effectiveFile)
            && !Path.IsPathFullyQualified(effectiveFile)
            && line is 0
            && column is 0)
        {
            effectiveFile = string.Empty;
        }

        // ProjectPath, TargetFramework and TaskName are resolved at event time:
        // HandleTaskFinished removes the task from _tasks, so a deferred
        // TaskName resolution at shutdown would see "" for every Csc diagnostic
        // and EvidenceCrossCheck (which counts only Csc diagnostics) would lose
        // them. The Configuration is deferred: the evaluation that yields the
        // Configuration can arrive after the diagnostic, and the context's
        // evaluation id is the only link the diagnostic's BuildEventContext
        // carries to that evaluation. BuildRecord resolves it via
        // ConfigurationOf(ProjectContextId) when the record is finalised.
        (string? projectPath, string? targetFramework) = ProjectOf(context);
        _pendingDiagnostics.Add(new PendingDiagnostic(
            Severity: severity,
            Code: code ?? string.Empty,
            File: effectiveFile,
            Line: line,
            Column: column,
            Message: message ?? string.Empty,
            Subcategory: subcategory ?? string.Empty,
            ProjectPath: projectPath,
            TargetFramework: targetFramework,
            TaskName: TaskNameOf(context),
            ProjectContextId: context?.ProjectContextId));
    }

    private BuildEvidenceDiagnostic ResolveDiagnostic(PendingDiagnostic pending)
    {
        return new BuildEvidenceDiagnostic(
            Severity: pending.Severity,
            Code: pending.Code,
            File: pending.File,
            Line: pending.Line,
            Column: pending.Column,
            Message: pending.Message,
            Subcategory: pending.Subcategory,
            ProjectPath: pending.ProjectPath,
            TargetFramework: pending.TargetFramework,
            TaskName: pending.TaskName,
            Configuration: pending.ProjectContextId is int id ? ConfigurationOf(id) : string.Empty);
    }

    private BuildEvidence BuildRecord()
    {
        string outerConfiguration = ResolveOuterConfiguration();

        Dictionary<(string ProjectPath, string TargetFramework, string Configuration), List<ProjectContext>> groups = [];
        List<(string ProjectPath, string TargetFramework, string Configuration)> keys = [];
        foreach (ProjectContext context in _contexts.Values)
        {
            string configuration = ConfigurationOf(context.ContextId);
            (string ProjectPath, string TargetFramework, string Configuration) key =
                (context.ProjectPath, context.TargetFramework, configuration);
            if (groups.TryAdd(key, [context]))
            {
                keys.Add(key);
            }
            else
            {
                groups[key].Add(context);
            }
        }

        keys.Sort(static (a, b) =>
        {
            int order = StringComparer.Ordinal.Compare(a.ProjectPath, b.ProjectPath);
            if (order is not 0)
            {
                return order;
            }

            order = StringComparer.Ordinal.Compare(a.TargetFramework, b.TargetFramework);
            if (order is not 0)
            {
                return order;
            }

            return StringComparer.Ordinal.Compare(a.Configuration, b.Configuration);
        });

        SplitByConfiguration(outerConfiguration, keys, groups, out List<BuildEvidenceProject> projects,
            out Dictionary<(string ProjectPath, string TargetFramework, string Configuration), List<ProjectContext>> nonOuterGroups);

        List<BuildEvidenceDiagnostic> diagnostics = [.. _pendingDiagnostics.Select(d => ResolveDiagnostic(d))];

        BuildEvidence evidence = new(
            SchemaVersion: BuildEvidence.CurrentSchemaVersion,
            Succeeded: _succeeded,
            OuterConfiguration: outerConfiguration,
            Projects: projects,
            OtherConfigurations: BuildOtherConfigurations(nonOuterGroups),
            Diagnostics: diagnostics,
            LoggerErrors: [.. _loggerErrors],
            SkippedImports: []);

        return _importRecorders.AttachSkippedImports(evidence);
    }

    // Walks each (path, TFM, configuration) group, runs the Csc uniqueness check,
    // and routes outer-configuration groups to BuildProjectEntry (recorded in
    // Projects) or keeps them in the dictionary for BuildOtherConfigurations to
    // fold later. Kept separate from BuildRecord so the recording step can be
    // read on its own.
    private void SplitByConfiguration(
        string outerConfiguration,
        List<(string ProjectPath, string TargetFramework, string Configuration)> keys,
        Dictionary<(string ProjectPath, string TargetFramework, string Configuration), List<ProjectContext>> groups,
        out List<BuildEvidenceProject> projects,
        out Dictionary<(string ProjectPath, string TargetFramework, string Configuration), List<ProjectContext>> nonOuterGroups)
    {
        projects = [];
        nonOuterGroups = [];
        bool outerIsEmpty = string.IsNullOrEmpty(outerConfiguration);
        foreach ((string path, string tfm, string configuration) in keys)
        {
            List<ProjectContext> contexts = groups[(path, tfm, configuration)];
            CheckCscUniqueness(path, tfm, configuration, contexts);
            if (string.Equals(configuration, outerConfiguration, StringComparison.Ordinal))
            {
                projects.Add(BuildProjectEntry(path, tfm, contexts));
                continue;
            }

            // Restore / protocol contexts (GenerateRestoreProjectPathWalk, GetTargetFrameworks,
            // Clean) carry no evaluated nor global Configuration and run no compile: they are
            // not evidence. Fail-closed when the build did run Csc in such a context - the
            // compile cannot be attributed without a configuration. When the outer
            // configuration itself is empty (no configuration anywhere, e.g. the logger's
            // fake-event tests), keep the current behaviour and treat the group as outer.
            if (!outerIsEmpty && string.IsNullOrEmpty(configuration))
            {
                if (GroupHasCsc(contexts))
                {
                    _loggerErrors.Add(
                        $"project '{path}' ran Csc in a context whose configuration could not be resolved; the compile cannot be attributed");
                }

                continue;
            }

            nonOuterGroups[(path, tfm, configuration)] = contexts;
        }
    }

    private static bool GroupHasCsc(List<ProjectContext> contexts)
    {
        foreach (ProjectContext c in contexts)
        {
            foreach (TaskRecord task in c.Tasks)
            {
                if (string.Equals(task.TaskName, CompilerTaskClassifier.CscTaskName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // The unique Configuration among entry-level project contexts
    // (other-configuration builds are listed,
    // not gated). Three sources per context, in this order:
    //   1. the evaluated value (the value the compile actually used - "dotnet
    //      build proj.csproj" with no -c relies on the SDK default that lives
    //      on the project's evaluation),
    //   2. the project's Configuration global property as it was started
    //      (cross-targeting outer builds with no inner evaluation),
    //   3. the empty string.
    //
    // Entry-level contexts are recorded contexts whose parent chain reaches the
    // root only through traversal contexts (.metaproj and solution files). A
    // non-traversal step stops the walk. Restore contexts are not traversal, so
    // a project whose only path to the root goes through restore is not
    // entry-level. The outer configuration is the single distinct value among
    // entry-level contexts:
    //   - entry-level, no contexts at all -> "" (no error, the Shutdown tests
    //     rely on this);
    //   - entry-level contexts exist but yield two or more distinct values ->
    //     "the outer build ran under N configurations (...); the outer
    //     configuration is ambiguous";
    //   - recorded contexts but no entry-level one -> "no entry project
    //     context; the outer configuration is unknown".
    private string ResolveOuterConfiguration()
    {
        if (_contexts.Count is 0)
        {
            return string.Empty;
        }

        SortedSet<string> entryConfigurations = [with(StringComparer.Ordinal)];
        foreach (ProjectContext ctx in _contexts.Values)
        {
            if (IsEntryLevel(ctx.ContextId))
            {
                _ = entryConfigurations.Add(ConfigurationOf(ctx.ContextId));
            }
        }

        if (entryConfigurations.Count is 0)
        {
            _loggerErrors.Add("no entry project context; the outer configuration is unknown");
            return string.Empty;
        }

        if (entryConfigurations.Count > 1)
        {
            string list = string.Join(
                ", ",
                entryConfigurations.Select(static c => $"'{c}'"));
            int count = entryConfigurations.Count;
            _loggerErrors.Add(
                $"the outer build ran under {count.ToString(CultureInfo.InvariantCulture)} configurations ({list}); the outer configuration is ambiguous");
            return string.Empty;
        }

        return entryConfigurations.First();
    }

    // Walks the parent chain from `contextId`. Returns true when the chain
    // reaches BuildEventContext.InvalidProjectContextId (the root) and every
    // step in between belongs to _traversalContexts. Cycles return false.
    private bool IsEntryLevel(int contextId)
    {
        int currentId = contextId;
        HashSet<int> visited = [];
        while (true)
        {
            if (!visited.Add(currentId))
            {
                return false;
            }

            if (!_parentContextId.TryGetValue(currentId, out int parentId))
            {
                return false;
            }

            if (parentId == BuildEventContext.InvalidProjectContextId)
            {
                return true;
            }

            if (!_traversalContexts.Contains(parentId))
            {
                return false;
            }

            currentId = parentId;
        }
    }

    // The Configuration for the given project context id. The three-source
    // order matches ResolveOuterConfiguration: the evaluated value (the value
    // the compile actually used), then the global property, then "".
    private string ConfigurationOf(int projectContextId)
    {
        if (_contexts.TryGetValue(projectContextId, out ProjectContext? ctx))
        {
            // 1. evaluated value
            if (_evaluationsById.TryGetValue(ctx.EvaluationId, out EvaluationRecord? eval)
                && eval.Properties.TryGetValue("Configuration", out string? evaluated)
                && !string.IsNullOrEmpty(evaluated))
            {
                return evaluated;
            }

            // 2. global property fallback
            if (!string.IsNullOrEmpty(ctx.GlobalConfiguration))
            {
                return ctx.GlobalConfiguration;
            }
        }

        return string.Empty;
    }

    // The per-group Csc uniqueness check, shared by every (path, TFM,
    // configuration) group. Two failure modes, both loggerErrors (the
    // record is then rejected):
    //   - two or more distinct evaluation ids contributed a Csc, the
    //     evidence is ambiguous about which evaluation the entry's
    //     properties came from;
    //   - two or more Csc tasks across the group, evidence about which
    //     compile the lint sees is ambiguous. The non-outer variant is
    //     not picked up by the lint's own BuildOne at all.
    private void CheckCscUniqueness(string path, string tfm, string configuration, List<ProjectContext> contexts)
    {
        int totalCscCount = 0;
        HashSet<int> cscEvaluationIds = [];
        foreach (ProjectContext c in contexts)
        {
            foreach (TaskRecord task in c.Tasks)
            {
                if (string.Equals(task.TaskName, CompilerTaskClassifier.CscTaskName, StringComparison.OrdinalIgnoreCase))
                {
                    totalCscCount++;
                    _ = cscEvaluationIds.Add(c.EvaluationId);
                }
            }
        }

        if (cscEvaluationIds.Count > 1)
        {
            int[] sortedIds = [.. cscEvaluationIds];
            Array.Sort(sortedIds);
            string ids = string.Join(
                ", ",
                sortedIds.Select(static id => id.ToString(CultureInfo.InvariantCulture)));
            _loggerErrors.Add(
                $"project '{path}' ran Csc under {cscEvaluationIds.Count.ToString(CultureInfo.InvariantCulture)} different evaluation ids ({ids}); evidence is ambiguous (target framework '{tfm}', configuration '{configuration}')");
        }
        else if (totalCscCount > 1)
        {
            _loggerErrors.Add(
                $"project '{path}' ran Csc {totalCscCount.ToString(CultureInfo.InvariantCulture)} times for target framework '{tfm}', configuration '{configuration}'; evidence is ambiguous");
        }
    }

    // Lists every non-outer (path, TFM, configuration) group as one row per
    // (path, configuration). TFMs across the same path+configuration collapse
    // into a sorted list; Compiled is true when at least one of the contexts
    // for that pair ran Csc.
    private static IReadOnlyList<BuildEvidenceOtherConfiguration> BuildOtherConfigurations(
        Dictionary<(string ProjectPath, string TargetFramework, string Configuration), List<ProjectContext>> nonOuterGroups)
    {
        Dictionary<(string ProjectPath, string Configuration), List<string>> tfmsByRow = [];
        Dictionary<(string ProjectPath, string Configuration), bool> compiledByRow = [];

        foreach (KeyValuePair<(string ProjectPath, string TargetFramework, string Configuration), List<ProjectContext>> entry in nonOuterGroups)
        {
            (string ProjectPath, string Configuration) rowKey = (entry.Key.ProjectPath, entry.Key.Configuration);
            if (!tfmsByRow.TryGetValue(rowKey, out List<string>? tfms))
            {
                tfms = [];
                tfmsByRow[rowKey] = tfms;
            }

            tfms.Add(entry.Key.TargetFramework);

            bool compiled = compiledByRow.TryGetValue(rowKey, out bool existing) && existing;
            foreach (ProjectContext ctx in entry.Value)
            {
                foreach (TaskRecord task in ctx.Tasks)
                {
                    if (string.Equals(task.TaskName, CompilerTaskClassifier.CscTaskName, StringComparison.OrdinalIgnoreCase))
                    {
                        compiled = true;
                        break;
                    }
                }

                if (compiled)
                {
                    break;
                }
            }

            compiledByRow[rowKey] = compiled;
        }

        List<BuildEvidenceOtherConfiguration> rows = [];
        foreach (KeyValuePair<(string ProjectPath, string Configuration), List<string>> entry in tfmsByRow.OrderBy(
            static kv => kv.Key,
            Comparer<(string ProjectPath, string Configuration)>.Create(static (a, b) =>
            {
                int order = StringComparer.Ordinal.Compare(a.ProjectPath, b.ProjectPath);
                return order is not 0 ? order : StringComparer.Ordinal.Compare(a.Configuration, b.Configuration);
            })))
        {
            entry.Value.Sort(StringComparer.Ordinal);
            rows.Add(new BuildEvidenceOtherConfiguration(
                ProjectPath: entry.Key.ProjectPath,
                Configuration: entry.Key.Configuration,
                TargetFrameworks: entry.Value,
                Compiled: compiledByRow[entry.Key]));
        }

        return rows;
    }

    // One entry per project context in the OUTER configuration
    // (other-configuration builds are listed,
    // not gated), keyed by project full path + TargetFramework
    // (Configuration is the implicit outer one). Properties come from the
    // evaluation of the context that ran the project's Csc task; with no Csc,
    // from the lowest remaining context id. The Csc uniqueness check (called
    // by BuildRecord before BuildProjectEntry) is what catches a duplicate
    // compile across evaluations; this method just picks properties and emits
    // the entry.
    private BuildEvidenceProject BuildProjectEntry(string path, string tfm, List<ProjectContext> contexts)
    {
        contexts.Sort(static (a, b) => a.ContextId.CompareTo(b.ContextId));

        int? firstCscEvaluationId = null;
        foreach (ProjectContext c in contexts)
        {
            foreach (TaskRecord task in c.Tasks)
            {
                if (string.Equals(task.TaskName, CompilerTaskClassifier.CscTaskName, StringComparison.OrdinalIgnoreCase))
                {
                    firstCscEvaluationId ??= c.EvaluationId;
                    break;
                }
            }
        }

        int propertiesEvaluationId = firstCscEvaluationId ?? contexts[0].EvaluationId;

        // Schema v6 (T2b): the row is assembled behind the import facade,
        // which attaches the imports of this evaluation; the import row
        // type the list carries stays out of the logger (SYA0103).
        return _importRecorders.ProjectEntry(
            path,
            tfm,
            PropertiesForEvaluation(propertiesEvaluationId),
            PackageReferencesForEvaluation(propertiesEvaluationId),
            [.. contexts.SelectMany(static c => c.Tasks).Select(static task => ToEvidence(task))],
            propertiesEvaluationId,
            MsBuildBinPathAgreesFor(propertiesEvaluationId));
    }

    // #923: the MSBuildBinPath link answer travels with the properties of the
    // same evaluation (the one that supplied them), so the lint reads one
    // consistent pair.
    private bool? MsBuildBinPathAgreesFor(int evaluationId)
    {
        return _evaluationsById.TryGetValue(evaluationId, out EvaluationRecord? byId)
            ? byId.MsBuildBinPathAgrees
            : null;
    }

    private static BuildEvidenceTask ToEvidence(TaskRecord task)
    {
        return new BuildEvidenceTask(
            TaskName: task.TaskName,
            TargetName: task.TargetName,
            TaskAssemblyLocation: task.TaskAssemblyLocation,
            CommandLine: task.CommandLine,
            Inputs: [.. task.Inputs],
            InputFileHashes: task.CscInputs?.InputFileHashes(),
            TrustPathAgreement: task.CscInputs?.TrustPathAgreement());
    }

    private SortedDictionary<string, string> PropertiesForEvaluation(int evaluationId)
    {
        Dictionary<string, string> merged = [with(StringComparer.OrdinalIgnoreCase)];
        if (_evaluationsById.TryGetValue(evaluationId, out EvaluationRecord? byId))
        {
            MergeMissing(merged, byId.Properties);
        }

        // Deterministic order: the record is diffed and read by tests.
        return new SortedDictionary<string, string>(merged, StringComparer.Ordinal);
    }

    // The PackageReference items from the same evaluation the project's
    // properties come from (fix 2's choice, applied to PackageReferences in fix
    // 3): one evaluation id drives both columns, so the lint can match what
    // the compiler saw against what the project listed.
    private IReadOnlyList<BuildEvidenceItem> PackageReferencesForEvaluation(int evaluationId)
    {
        if (_evaluationsById.TryGetValue(evaluationId, out EvaluationRecord? byId))
        {
            return [.. byId.PackageReferences];
        }

        return [];
    }

    private static string? TargetFrameworkOf(ProjectStartedEventArgs e)
    {
        if (e.GlobalProperties is not IEnumerable<KeyValuePair<string, string>> globalProperties)
        {
            return null;
        }

        foreach ((string name, string value) in globalProperties)
        {
            if (string.Equals(name, "TargetFramework", StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }

    // The Configuration global property of the project's ProjectStarted, the
    // fallback when the evaluated value (the value the compile actually used)
    // has no entry under "Configuration" - which happens for cross-targeting outer
    // builds and any context without an evaluated property.
    private static string GlobalConfigurationOf(ProjectStartedEventArgs e)
    {
        if (e.GlobalProperties is not IEnumerable<KeyValuePair<string, string>> globalProperties)
        {
            return string.Empty;
        }

        foreach ((string name, string value) in globalProperties)
        {
            if (string.Equals(name, "Configuration", StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return string.Empty;
    }

    private (string? ProjectPath, string? TargetFramework) ProjectOf(BuildEventContext? context)
    {
        if (context is not null && _contexts.TryGetValue(context.ProjectContextId, out ProjectContext? project))
        {
            return (project.ProjectPath, project.TargetFramework);
        }

        return (null, null);
    }

    private TaskRecord? TaskFor(BuildEventContext? context)
    {
        if (context is null)
        {
            return null;
        }

        return _tasks.TryGetValue(
            (context.ProjectContextId, context.TargetId, context.TaskId),
            out TaskRecord? task)
            ? task
            : null;
    }

    private bool IsRejectedCompilerTask(BuildEventContext? context)
    {
        if (context is null)
        {
            return false;
        }

        return _rejectedCompilerTasks.Contains((context.ProjectContextId, context.TargetId, context.TaskId));
    }

    private void RecordUnrecordedCompilerCommandLine(BuildEventContext? context, string commandLine)
    {
        List<string> tokens = CompilerTaskClassifier.TokenizeCommandLine(commandLine);
        string firstToken = tokens.Count is 0 ? string.Empty : tokens[0];
        string projectInfo = ProjectContextText(context);
        _loggerErrors.Add(
            $"command line is a compiler invocation but the task is not a recorded Csc task (first token '{firstToken}'){projectInfo}");
    }

    // " (project '<path>')" when the project context is recorded, " (project
    // context id N)" otherwise, or "" when the context itself is null. Used by
    // the new fail-closed messages so the project file is named when known.
    private string ProjectContextText(BuildEventContext? context)
    {
        if (context is null)
        {
            return string.Empty;
        }

        if (_contexts.TryGetValue(context.ProjectContextId, out ProjectContext? project))
        {
            return $" (project '{project.ProjectPath}')";
        }

        return $" (project context id {context.ProjectContextId.ToString(CultureInfo.InvariantCulture)})";
    }

    // "project '<path>'" when the project context is recorded, "project context
    // id N" otherwise, or "unknown project" when the context itself is null.
    // Used by the evaluation-snapshot fail-closed messages so the project file
    // is named when known.
    private string ProjectNameFor(BuildEventContext? context)
    {
        if (context is null)
        {
            return "unknown project";
        }

        if (_contexts.TryGetValue(context.ProjectContextId, out ProjectContext? project))
        {
            return $"project '{project.ProjectPath}'";
        }

        return $"project context id {context.ProjectContextId.ToString(CultureInfo.InvariantCulture)}";
    }

    // Invoked through the EvaluationSnapshots failure callback, synchronously,
    // while HandleProjectEvaluationFinished holds the state lock. Adds a
    // single line naming the project, the snapshot kind, the attempt count and
    // the last exception type and message.
    private void RecordEvaluationSnapshotFailure(Exception? ex, string projectName, string what)
    {
        string message = ex is null
            ? $"could not snapshot the {what} for {projectName} after {EvaluationSnapshots.SnapshotAttempts} attempts"
            : $"could not snapshot the {what} for {projectName} after {EvaluationSnapshots.SnapshotAttempts} attempts: {ex.GetType().Name}: {ex.Message}";
        _loggerErrors.Add(message);
    }

    private static EvaluationRecord GetOrAdd(Dictionary<int, EvaluationRecord> dictionary, int key)
    {
        if (!dictionary.TryGetValue(key, out EvaluationRecord? value))
        {
            value = new EvaluationRecord();
            dictionary[key] = value;
        }

        return value;
    }

    private static void MergeMissing(Dictionary<string, string> target, Dictionary<string, string> source)
    {
        foreach ((string name, string value) in source)
        {
            _ = target.TryAdd(name, value);
        }
    }

    // Called from a catch block only, never while the state lock is held.
    private void RecordLoggerError(string stage, Exception exception)
    {
        lock (_stateLock)
        {
            // The message of the failure can quote consumer-controlled
            // words (a path of the project being built): the record
            // keeps them raw, and the reader neutralises them at its
            // one sink, once (#1246, opus batch 92985711 minor 3).
            _loggerErrors.Add($"{stage}: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private sealed class ProjectContext
    {
        public required int ContextId { get; init; }
        public required int ParentContextId { get; init; }
        public required string ProjectPath { get; init; }
        public required string TargetFramework { get; init; }
        // The Configuration global property the project was started with, captured
        // for the fallback path of ResolveOuterConfiguration and ConfigurationOf when
        // no evaluated value reaches the same name. Empty string when no global
        // property was set.
        public required string GlobalConfiguration { get; init; }
        public required int EvaluationId { get; init; }
        public List<TaskRecord> Tasks { get; } = [];
    }

    // A diagnostic whose project, TFM and task are captured at event time and
    // whose Configuration is resolved from ProjectContextId in BuildRecord:
    // the evaluation that yields the Configuration can arrive after the
    // diagnostic, so the project context id is the only link the record needs
    // to look it up. ProjectPath/TargetFramework/TaskName are NOT
    // re-resolved here, on purpose - HandleTaskFinished has removed the task
    // from _tasks by the time Shutdown runs, so a deferred TaskName would be
    // empty for every Csc diagnostic.
    private sealed record PendingDiagnostic(
        string Severity,
        string Code,
        string File,
        int Line,
        int Column,
        string Message,
        string Subcategory,
        string? ProjectPath,
        string? TargetFramework,
        string TaskName,
        int? ProjectContextId);

    // The per-evaluation capture: evaluated properties (the fixed name list) and
    // the PackageReference items read from the same evaluation id, kept together
    // so BuildProjectEntry can serve both columns from one id (fix 2's choice
    // for properties, fix 3's choice for PackageReferences).
    private sealed class EvaluationRecord
    {
        public Dictionary<string, string> Properties { get; } = [with(StringComparer.OrdinalIgnoreCase)];
        public List<BuildEvidenceItem> PackageReferences { get; } = [];

        // #923: the build-time TrustPathPrefixes.Agree answer for the recorded
        // MSBuildBinPath joined with this evaluation's MSBuildProjectDirectory;
        // null until captured (and permanently null when the build did not run
        // with `hashInputs`).
        public bool? MsBuildBinPathAgrees { get; set; }

        // #923: the capture behind that answer, judged on the spelling the
        // lint applies it to - a relative MSBuildBinPath joined with the
        // evaluated MSBuildProjectDirectory of this record, because
        // ApplyNetCoreRootFromMsbuildBinPath collapses that joined form. A
        // missing or empty property leaves the answer null, which the schema
        // records as absent (the lint fails closed on it); a relative bin
        // path with no usable project directory records false (fail closed,
        // inside AgreeOnJoinedSpec), never Agree on the bare relative value.
        // Taken here, at evaluation, and NOT rechecked at TaskFinished
        // (unlike the Csc item answers): the path comes from the gate's own
        // trusted dotnet, so a swap inside the build window needs control of
        // the SDK install - the accepted residual.
        public void CaptureMsBuildBinPathAgreement()
        {
            if (!Properties.TryGetValue("MSBuildBinPath", out string? binPath) || string.IsNullOrEmpty(binPath))
            {
                return;
            }

            string projectDirectory = Properties.TryGetValue("MSBuildProjectDirectory", out string? evaluatedDirectory)
                ? evaluatedDirectory ?? string.Empty
                : string.Empty;
            MsBuildBinPathAgrees = TrustPathAgreements.AgreeOnJoinedSpec(projectDirectory, binPath);
        }
    }

    private sealed class TaskRecord
    {
        public required string TaskName { get; init; }
        public required string TargetName { get; init; }
        public required string TaskAssemblyLocation { get; init; }
        public string? CommandLine { get; set; }
        public List<BuildEvidenceTaskParameter> Inputs { get; } = [];

        // #923: the per-Csc-task input record - the file hashes (#478) and
        // the trust-path link answers together; null when the build did not
        // run with `hashInputs` (then the record carries no InputFileHashes
        // and no TrustPathAgreement either).
        public CscInputRecord? CscInputs { get; init; }
    }
}
