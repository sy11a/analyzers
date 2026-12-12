using System.Text.Json;

namespace Sy11a.Gate;

public static class SarifReportWriter
{
    // `shownMask` (opt-in, null by default) masks the repository root the
    // SRCROOT base carries - and every extra base - before it becomes a
    // file uri: a gate whose root is named text (the opsec gate, M4 of the
    // review over #1300 + #1305) binds one, and a gate that binds none
    // writes the same bytes as before. The mask sees the path before the
    // uri is built, so an escaped character cannot split what it matches.
    // The uri base of a path the mask's whole-text fallback replaced (N1 of the
    // review over #1307): a fixed placeholder, never a spelling a resolver would
    // turn into the working directory the mask exists to hide.
    private const string MaskedBaseUri = "file:///***/";

    public static void Write(
        CheckReport report,
        string repositoryRoot,
        string toolVersion,
        Stream output,
        string toolName = "sy11a-lint",
        Func<string, string>? shownMask = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(toolVersion);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(toolName);
        RefuseUndeclaredBases(report);
        using Utf8JsonWriter jw = new(output, new JsonWriterOptions { Indented = true });
        jw.WriteStartObject();
        jw.WriteString("$schema", "https://json.schemastore.org/sarif-2.1.0.json");
        jw.WriteString("version", "2.1.0");
        jw.WriteStartArray("runs");
        jw.WriteStartObject();

        WriteTool(jw, report, toolVersion, toolName);
        WriteOriginalUriBaseIds(jw, report, repositoryRoot, shownMask);
        WriteInvocation(jw, report);
        WriteResults(jw, report);

        jw.WriteEndObject();
        jw.WriteEndArray();
        jw.WriteEndObject();
    }

    private static void WriteTool(Utf8JsonWriter jw, CheckReport report, string toolVersion, string toolName)
    {
        jw.WriteStartObject("tool");
        jw.WriteStartObject("driver");
        jw.WriteString("name", toolName);
        jw.WriteString("version", toolVersion);
        jw.WriteStartArray("rules");
        foreach (RuleInfo rule in report.Rules)
        {
            WriteRule(jw, rule);
        }
        jw.WriteEndArray();
        jw.WriteEndObject();
        jw.WriteEndObject();
    }

    private static void WriteRule(Utf8JsonWriter jw, RuleInfo rule)
    {
        jw.WriteStartObject();
        jw.WriteString("id", rule.Id);
        jw.WriteStartObject("shortDescription");
        jw.WriteString("text", rule.Title);
        jw.WriteEndObject();
        if (rule.FullDescription is not null)
        {
            jw.WriteStartObject("fullDescription");
            jw.WriteString("text", rule.FullDescription);
            jw.WriteEndObject();
        }
        if (rule.HelpUri is not null)
        {
            jw.WriteString("helpUri", rule.HelpUri.OriginalString);
        }
        if (rule.Why is not null)
        {
            jw.WriteStartObject("properties");
            jw.WriteString("sy11a.why", rule.Why);
            jw.WriteString("sy11a.do", rule.Do ?? string.Empty);
            jw.WriteString("sy11a.not", rule.Not ?? string.Empty);
            jw.WriteEndObject();
        }
        jw.WriteEndObject();
    }

    private static void WriteOriginalUriBaseIds(Utf8JsonWriter jw, CheckReport report, string repositoryRoot, Func<string, string>? shownMask)
    {
        jw.WriteStartObject("originalUriBaseIds");
        jw.WriteStartObject("SRCROOT");
        jw.WriteString("uri", BaseUri(repositoryRoot, shownMask));
        jw.WriteEndObject();
        WriteExtraUriBaseIds(jw, report.Sections?.UriBases, shownMask);
        jw.WriteEndObject();
    }

    // The bases a finding can be relative to besides the repository (a host
    // finding, relative to the dotnet root): one entry per base id, in
    // ordinal key order. The repository base is not replaceable, so an id
    // equal to SRCROOT is skipped.
    private static void WriteExtraUriBaseIds(Utf8JsonWriter jw, IReadOnlyDictionary<string, string>? uriBases, Func<string, string>? shownMask)
    {
        if (uriBases is not { Count: > 0 })
        {
            return;
        }

        foreach (string id in uriBases.Keys.Order(StringComparer.Ordinal))
        {
            if (string.Equals(id, "SRCROOT", StringComparison.Ordinal))
            {
                continue;
            }

            jw.WriteStartObject(id);
            jw.WriteString("uri", BaseUri(uriBases[id], shownMask));
            jw.WriteEndObject();
        }
    }

    // The uri of one base id once the mask has seen it: the masked path's own uri
    // when the mask left a fully qualified path, and the fixed placeholder when it
    // did not - the whole-text `***` fallback of a mask (a root that holds a
    // fragment through a compatibility form) must never be resolved against the
    // process's working directory, which in the hook is the root itself. A gate
    // that binds no mask keeps the exact bytes it always wrote.
    private static string BaseUri(string path, Func<string, string>? shownMask)
    {
        if (shownMask is not { } mask)
        {
            return PathHelper.RootToFileUri(path).AbsoluteUri;
        }

        string shown = mask(path);
        return Path.IsPathFullyQualified(shown) ? PathHelper.RootToFileUri(shown).AbsoluteUri : MaskedBaseUri;
    }

    private static void WriteInvocation(Utf8JsonWriter jw, CheckReport report)
    {
        jw.WriteStartArray("invocations");
        jw.WriteStartObject();
        jw.WriteBoolean("executionSuccessful", report.ExitCode is not 2);
        if (report.Problems.Count > 0)
        {
            WriteNotifications(jw, report.Problems);
        }
        WriteInvocationProperties(jw, report);
        jw.WriteEndObject();
        jw.WriteEndArray();
    }

    private static void WriteNotifications(Utf8JsonWriter jw, IReadOnlyList<ToolProblem> problems)
    {
        jw.WriteStartArray("toolExecutionNotifications");
        foreach (ToolProblem p in problems)
        {
            jw.WriteStartObject();
            jw.WriteStartObject("descriptor");
            jw.WriteString("id", p.Id);
            jw.WriteEndObject();
            jw.WriteStartObject("message");
            jw.WriteString("text", p.Message);
            jw.WriteEndObject();
            jw.WriteString("level", "error");
            jw.WriteEndObject();
        }
        jw.WriteEndArray();
    }

    private static void WriteInvocationProperties(Utf8JsonWriter jw, CheckReport report)
    {
        jw.WriteStartObject("properties");
        jw.WriteString("sy11a.status", StatusString(report.Status));
        jw.WriteNumber("sy11a.exitCode", report.ExitCode);
        jw.WriteString("sy11a.mode", report.Run?.Mode ?? "full");
        JsonMembers.WriteStrings(jw, "sy11a.sourceLogs", report.SourceLogs);

        CheckRunInfo? run = report.Run;
        if (run is not null)
        {
            WriteRunBase(jw, run);
            WriteRunChangedFiles(jw, run);
            if (run.FullReason is not null)
            {
                jw.WriteString("sy11a.fullReason", run.FullReason);
            }
            WriteRunSelectedProjects(jw, run);
            WriteRunOtherConfigurations(jw, run);
            if (run.BuildSeconds is not null)
            {
                jw.WriteNumber("sy11a.buildSeconds", run.BuildSeconds.Value);
            }
        }

        WriteSettings(jw, report);
        WriteNotChecked(jw, report);
        WriteAdvisory(jw, report);
        jw.WriteEndObject();
    }

    // The settings that differ from their default (decision 0010): one object
    // per setting, with the ceiling only when the setting has one. Absent
    // when the report carries no settings at all.
    private static void WriteSettings(Utf8JsonWriter jw, CheckReport report)
    {
        JsonMembers.WriteObjects(jw, "sy11a.settings", report.Sections?.Settings, static (w, setting) =>
        {
            w.WriteString("key", setting.Key);
            w.WriteString("default", setting.Default);
            w.WriteString("value", setting.Value);
            if (setting.Ceiling is null)
            {
                return;
            }

            w.WriteString("ceiling", setting.Ceiling);
        });
    }

    private static void WriteNotChecked(Utf8JsonWriter jw, CheckReport report)
    {
        JsonMembers.WriteObjects(jw, "sy11a.notChecked", report.Sections?.NotChecked, static (w, rule) =>
        {
            w.WriteString("ruleId", rule.RuleId);
            w.WriteString("reason", rule.Reason);
        });
    }

    private static void WriteAdvisory(Utf8JsonWriter jw, CheckReport report)
    {
        IReadOnlyList<AdvisorySignal>? advisory = report.Sections?.Advisory;
        if (advisory is null)
        {
            return;
        }

        jw.WriteStartArray("sy11a.advisory");
        foreach (AdvisorySignal signal in advisory)
        {
            jw.WriteStartObject();
            jw.WriteString("kind", signal.Kind);
            if (signal.Path is not null)
            {
                jw.WriteString("path", signal.Path);
            }
            if (signal.Line > 0)
            {
                jw.WriteNumber("line", signal.Line);
            }
            jw.WriteString("message", signal.Message);
            if (signal.Detail is not null)
            {
                jw.WriteString("detail", signal.Detail);
            }
            jw.WriteEndObject();
        }
        jw.WriteEndArray();
    }

    private static void WriteRunBase(Utf8JsonWriter jw, CheckRunInfo run)
    {
        if (run.BaseRef is null && run.BaseSha is null)
        {
            return;
        }
        jw.WriteStartObject("sy11a.base");
        if (run.BaseRef is not null)
        {
            jw.WriteString("ref", run.BaseRef);
        }
        if (run.BaseSha is not null)
        {
            jw.WriteString("sha", run.BaseSha);
        }
        jw.WriteEndObject();
    }

    private static void WriteRunChangedFiles(Utf8JsonWriter jw, CheckRunInfo run)
        => JsonMembers.WriteStrings(jw, "sy11a.changedFiles", run.ChangedFiles);

    private static void WriteRunSelectedProjects(Utf8JsonWriter jw, CheckRunInfo run)
    {
        WriteRows(
            jw,
            "sy11a.selectedProjects",
            run.SelectedProjects,
            ("project", static project => project.Name),
            ("path", static project => project.Path),
            ("reason", static project => project.Reason),
            ("via", static project => project.Via));
    }

    // Per operator ruling 2026-10-16: other-configuration builds are listed,
    // not gated. One {project, path, configuration} per row, written the same way
    // as WriteRunSelectedProjects. Absent when no other-configuration build ran.
    private static void WriteRunOtherConfigurations(Utf8JsonWriter jw, CheckRunInfo run)
    {
        WriteRows(
            jw,
            "sy11a.otherConfigurations",
            run.OtherConfigurations,
            ("project", static row => row.Name),
            ("path", static row => row.Path),
            ("configuration", static row => row.Configuration));
    }

    // One array of row objects under `name`: one object per item, its members
    // exactly the `columns` pairs, in the order given, each carrying the value
    // its getter returns. A null getter value is skipped, so a column appears
    // only when the row has one (the `via`/`ceiling` shape); a null `items`
    // writes nothing, not an empty array, like `JsonMembers.WriteObjects`.
    // The member sequences of the per-run sections are data rows, so the walk
    // is this one loop and the framing stays in `JsonMembers`.
    private static void WriteRows<T>(
        Utf8JsonWriter jw,
        string name,
        IEnumerable<T>? items,
        params (string Member, Func<T, string?> Value)[] columns)
    {
        if (items is null)
        {
            return;
        }

        jw.WriteStartArray(name);
        foreach (T item in items)
        {
            jw.WriteStartObject();
            foreach ((string member, Func<T, string?> value) in columns)
            {
                string? text = value(item);
                if (text is null)
                {
                    continue;
                }

                jw.WriteString(member, text);
            }

            jw.WriteEndObject();
        }

        jw.WriteEndArray();
    }

    private static void WriteResults(Utf8JsonWriter jw, CheckReport report)
    {
        jw.WriteStartArray("results");
        foreach (Finding f in report.Findings)
        {
            WriteResult(jw, f);
        }
        jw.WriteEndArray();
    }

    // The base ids a finding's path may name: SRCROOT, which this
    // writer declares itself, plus every id of the report's UriBases.
    private static IReadOnlySet<string> DeclaredBaseIds(CheckReport report)
    {
        HashSet<string> ids = [with(StringComparer.Ordinal), "SRCROOT"];
        if (report.Sections?.UriBases is { } uriBases)
        {
            ids.UnionWith(uriBases.Keys);
        }

        return ids;
    }

    // A path base id the report does not declare is a programming error,
    // refused here, before the writer exists: disposing a writer that
    // stopped mid-document would still flush partial JSON into the
    // caller's stream, and the SARIF must never carry a uriBaseId no
    // run declares.
    private static void RefuseUndeclaredBases(CheckReport report)
    {
        IReadOnlySet<string> bases = DeclaredBaseIds(report);
        foreach (Finding f in report.Findings)
        {
            string? baseId = f.Details?.PathBaseId;
            if (baseId is not null && !bases.Contains(baseId))
            {
                throw new InvalidOperationException(
                    $"the path base id '{baseId}' of the finding of rule {f.RuleId} is not declared by the report");
            }
        }
    }

    private static void WriteResult(Utf8JsonWriter jw, Finding f)
    {
        jw.WriteStartObject();
        jw.WriteString("ruleId", f.RuleId);
        jw.WriteString("level", f.Level);
        jw.WriteStartObject("message");
        jw.WriteString("text", f.Message);
        jw.WriteEndObject();
        if (!string.IsNullOrEmpty(f.Path))
        {
            WriteResultLocation(jw, f);
        }
        WriteResultProperties(jw, f);
        jw.WriteEndObject();
    }

    private static void WriteResultLocation(Utf8JsonWriter jw, Finding f)
    {
        jw.WriteStartArray("locations");
        jw.WriteStartObject();
        jw.WriteStartObject("physicalLocation");
        WriteArtifactLocation(jw, f);
        WriteRegion(jw, f);
        jw.WriteEndObject();
        jw.WriteEndObject();
        jw.WriteEndArray();
    }

    // A finding that names a base besides the repository (a host finding,
    // relative to the dotnet root) writes its path under that base id; the
    // absolute-path branch does not apply to it.
    private static void WriteArtifactLocation(Utf8JsonWriter jw, Finding f)
    {
        string? baseId = f.Details?.PathBaseId;
        jw.WriteStartObject("artifactLocation");
        if (baseId is null && PathHelper.IsAbsolutePath(f.Path))
        {
            jw.WriteString("uri", PathHelper.PathToFileUri(f.Path).AbsoluteUri);
        }
        else
        {
            string escaped = string.Join('/', f.Path.Split('/').Select(segment => Uri.EscapeDataString(segment)));
            jw.WriteString("uri", escaped);
            jw.WriteString("uriBaseId", baseId ?? "SRCROOT");
        }
        jw.WriteEndObject();
    }

    private static void WriteRegion(Utf8JsonWriter jw, Finding f)
    {
        if (f.StartLine <= 0)
        {
            return;
        }
        jw.WriteStartObject("region");
        jw.WriteNumber("startLine", f.StartLine);
        if (f.StartColumn > 0)
        {
            jw.WriteNumber("startColumn", f.StartColumn);
        }
        if (f.EndLine > 0)
        {
            jw.WriteNumber("endLine", f.EndLine);
        }
        if (f.EndColumn > 0)
        {
            jw.WriteNumber("endColumn", f.EndColumn);
        }
        jw.WriteEndObject();
    }

    private static void WriteResultProperties(Utf8JsonWriter jw, Finding f)
    {
        jw.WriteStartObject("properties");
        JsonMembers.WriteStrings(jw, "sy11a.projects", f.Projects);
        JsonMembers.WriteStrings(jw, "sy11a.targetFrameworks", f.TargetFrameworks);
        WriteFindingDetails(jw, f);
        jw.WriteEndObject();
    }

    private static void WriteFindingDetails(Utf8JsonWriter jw, Finding f)
    {
        FindingDetails? details = f.Details;
        if (details is null)
        {
            return;
        }

        if (details.Subject is not null)
        {
            jw.WriteString("sy11a.subject", details.Subject);
        }

        if (details.Subject is not null && f.StartLine > 0)
        {
            jw.WriteNumber("sy11a.subjectLine", f.StartLine);
        }

        if (details.FixSafety is not null)
        {
            jw.WriteString("sy11a.fix.safety", details.FixSafety);
        }

        if (details.FixCommand is not null)
        {
            jw.WriteString("sy11a.fix.command", details.FixCommand);
        }

        bool? fixSharedRef = details.FixSharedRef;
        if (fixSharedRef is null)
        {
            return;
        }

        jw.WriteBoolean("sy11a.fix.sharedRef", fixSharedRef.Value);
    }

    private static string StatusString(CheckStatus status)
    {
        return status switch
        {
            CheckStatus.Clean => "clean",
            CheckStatus.Findings => "findings",
            CheckStatus.NothingAffected => "nothing-affected",
            CheckStatus.Error => "error",
            _ => "error",
        };
    }
}