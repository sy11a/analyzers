using System.Text.Json;
using Sy11a.Gate;

namespace Sy11a.Test.Mutation;

// The JSON output of `sy11a-test mutate` (case 0002 M4, R-090, R-091,
// R-093). Property order is part of the contract; a nightly script
// reads by name. Pure: writes JSON, no file system, no culture.
internal static class MutateOutput
{
    // Writes the JSON to the given stream; the caller owns it.
    public static void Write(
        Stream outputStream,
        string head,
        string? baseSha,
        string? baseRef,
        IReadOnlyList<SelectedSurvivor> survivors,
        SurvivorCounts counts,
        IReadOnlyList<string> notes,
        IReadOnlyList<MutationRunSummary> runs,
        IReadOnlyList<MutationModuleScore> modules,
        IReadOnlyList<string> skippedLarge)
    {
        ArgumentNullException.ThrowIfNull(outputStream);
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(survivors);
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(skippedLarge);

        JsonWriterOptions options = new() { Indented = true };
        using Utf8JsonWriter jw = new(outputStream, options);
        jw.WriteStartObject();

        WriteHeader(jw, head, baseSha, baseRef);
        WriteSurvivors(jw, survivors);
        WriteCounts(jw, counts);
        WriteNotes(jw, notes);
        WriteRuns(jw, runs);
        WriteModules(jw, modules);
        WriteSkippedLarge(jw, skippedLarge);

        jw.WriteEndObject();
    }

    private static void WriteHeader(Utf8JsonWriter jw, string head, string? baseSha, string? baseRef)
    {
        jw.WriteString("head", head);
        jw.WriteString("base", baseSha);
        jw.WriteString("baseRef", baseRef);
    }

    private static void WriteSurvivors(Utf8JsonWriter jw, IReadOnlyList<SelectedSurvivor> survivors)
        => JsonMembers.WriteObjects(jw, "survivors", survivors, static (w, survivor) => WriteSurvivor(w, survivor));

    private static void WriteCounts(Utf8JsonWriter jw, SurvivorCounts counts)
    {
        jw.WriteStartObject("counts");
        jw.WriteNumber("survivedMutants", counts.SurvivedMutants);
        jw.WriteNumber("survivedLines", counts.SurvivedLines);
        jw.WriteNumber("droppedByCap", counts.DroppedByCap);
        jw.WriteNumber("noFastTest", counts.NoFastTest);
        jw.WriteEndObject();
    }

    private static void WriteNotes(Utf8JsonWriter jw, IReadOnlyList<string> notes)
        => JsonMembers.WriteStrings(jw, "notes", notes);

    private static void WriteRuns(Utf8JsonWriter jw, IReadOnlyList<MutationRunSummary> runs)
        => JsonMembers.WriteObjects(jw, "runs", runs, static (w, run) => WriteRun(w, run));

    private static void WriteModules(Utf8JsonWriter jw, IReadOnlyList<MutationModuleScore> modules)
        => JsonMembers.WriteObjects(jw, "modules", modules, static (w, module) => WriteModule(w, module));

    private static void WriteSkippedLarge(Utf8JsonWriter jw, IReadOnlyList<string> skippedLarge)
        => JsonMembers.WriteStrings(jw, "skippedLarge", skippedLarge);

    // The members of one survivor: the object frame is the helper's
    // (`WriteObjects`), these are the object's own fields, in the
    // contract's order.
    private static void WriteSurvivor(Utf8JsonWriter jw, SelectedSurvivor survivor)
    {
        jw.WriteString("file", survivor.File);
        jw.WriteNumber("startLine", survivor.StartLine);
        jw.WriteNumber("startColumn", survivor.StartColumn);
        jw.WriteNumber("endLine", survivor.EndLine);
        jw.WriteNumber("endColumn", survivor.EndColumn);
        jw.WriteString("mutator", survivor.Mutator);
        jw.WriteString("originalText", survivor.OriginalText);
        jw.WriteString("replacement", survivor.Replacement);
        jw.WriteStartArray("coveringTests");
        foreach (string test in survivor.CoveringTests)
        {
            jw.WriteStringValue(test);
        }

        jw.WriteEndArray();
        jw.WriteNumber("methodComplexity", survivor.MethodComplexity);
    }

    // The members of one mutation run, in the contract's order; the
    // score is a member either way — a number, or null when the run
    // measured none.
    private static void WriteRun(Utf8JsonWriter jw, MutationRunSummary run)
    {
        jw.WriteString("testProject", run.TestProject);
        jw.WriteString("productionProject", run.ProductionProject);
        jw.WriteString("tier", run.Tier);
        jw.WriteNumber("mutants", run.Mutants);
        jw.WriteNumber("tested", run.Tested);
        jw.WriteNumber("killed", run.Killed);
        jw.WriteNumber("survived", run.Survived);
        jw.WriteNumber("noCoverage", run.NoCoverage);
        jw.WriteNumber("timeout", run.Timeout);
        if (run.Score is { } score)
        {
            jw.WriteNumber("score", score);
        }
        else
        {
            jw.WriteNull("score");
        }
    }

    // The members of one module's score, in the contract's order.
    private static void WriteModule(Utf8JsonWriter jw, MutationModuleScore module)
    {
        jw.WriteString("module", module.Module);
        if (module.Score is { } score)
        {
            jw.WriteNumber("score", score);
        }
        else
        {
            jw.WriteNull("score");
        }

        jw.WriteNumber("mutants", module.Mutants);
    }
}
