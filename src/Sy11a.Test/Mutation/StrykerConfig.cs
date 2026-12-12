using System.Globalization;
using System.Text.Json;

namespace Sy11a.Test.Mutation;

// The `stryker-config.json` writer (case 0002 M4, T42). Stryker 5.0.0 reads
// the configuration file at the path `--config-file` names; we write the
// canonical shape it expects - a single root object whose key is
// `"stryker-config"` and whose value holds `test-runner: mtp`,
// `concurrency: 1`, `mutation-level: Standard`, the production csproj file
// name, the `--mutate` patterns (when the caller has any), `reporters:
// ["json"]` and the tier's `additional-timeout` in milliseconds. When the
// caller resolved a production LangVersion it also carries
// `language-version` (#1541). Stryker 5.0.0 rejects any other root shape
// ("must contain a single \"stryker-config\" root object"). The defaults
// Stryker ships are the ones the brief requires; this writer does not
// include any field not named in the brief. When the patterns list is empty
// (`--full`, R-093: a whole-project run) the `"mutate"` key is omitted, so
// Stryker applies its own default and mutates every source file of the
// project; no pattern list stands in for "everything".
internal static class StrykerConfig
{
    public static void Write(
        string configPath,
        string projectFileName,
        IReadOnlyList<string> mutatePatterns,
        TimeSpan additionalTimeout,
        string? languageVersion = null)
    {
        ArgumentNullException.ThrowIfNull(configPath);
        ArgumentException.ThrowIfNullOrEmpty(projectFileName);
        ArgumentNullException.ThrowIfNull(mutatePatterns);

        long additionalTimeoutMs = (long)additionalTimeout.TotalMilliseconds;

        using FileStream stream = File.Create(configPath);
        using Utf8JsonWriter jw = new(stream, new JsonWriterOptions { Indented = true });
        jw.WriteStartObject();
        jw.WriteStartObject("stryker-config");
        jw.WriteString("test-runner", "mtp");
        jw.WriteNumber("concurrency", 1);
        jw.WriteString("mutation-level", "Standard");
        jw.WriteString("project", projectFileName);
        if (mutatePatterns.Count > 0)
        {
            jw.WriteStartArray("mutate");
            foreach (string pattern in mutatePatterns)
            {
                jw.WriteStringValue(pattern);
            }
            jw.WriteEndArray();
        }
        jw.WriteStartArray("reporters");
        jw.WriteStringValue("json");
        jw.WriteEndArray();
        jw.WriteNumber("additional-timeout", additionalTimeoutMs);
        if (MutationLanguageVersion(languageVersion) is { } mutantLanguageVersion)
        {
            jw.WriteString("language-version", mutantLanguageVersion);
        }
        jw.WriteEndObject();
        jw.WriteEndObject();
    }

    // The dialect of the mutation build's own compilation (#1541). Stryker
    // compiles every mutant in-process with the Roslyn bundled in its own
    // tool package - never with the SDK that builds the solution, and never
    // through MSBuild - so the dialect is this option alone, and a symbolic
    // value (`latest`, the option's default) is re-resolved against
    // Stryker's own, older Roslyn. Since the build compiler's `latest`
    // dialect (SDK 11, Roslyn 5.12) accepts constructs that Stryker's
    // bundled Roslyn 5.9 only knows as Preview - collection expression
    // arguments - every mutant compile of such a construct died with CS8652
    // ("The feature 'collection expression arguments' is currently in
    // Preview and *unsupported*"), Safe Mode stripped the mutations, the
    // second pass left the project unbuildable, Stryker aborted ("Failed to
    // build mutated version") and the run scored 0.00%. A symbolic
    // production LangVersion is therefore sent as `preview`: the one dialect
    // of Stryker's Roslyn that covers what a newer build compiler accepts at
    // `latest`, so the mutant build compiles whatever the normal build
    // compiles. Stryker accepts only its own enum names (`Default`,
    // `CSharp2`..`CSharp14`, `CSharp7_1`.., `LatestMajor`, `Preview`,
    // `Latest`) and rejects every numeric form, so a numeric fact is
    // translated: `N`/`N.0` becomes `CSharpN` (the major wins, so `13.1` ->
    // `CSharp13`), with `7.1`/`7.2`/`7.3` mapped to `CSharp7_1`.. and any
    // other `7.x` to `CSharp7`. A major of 15 or more (`15.0` - the SDK's
    // effective default when a project sets no LangVersion - and up) is
    // newer than the latest stable dialect of Stryker's Roslyn, so it is
    // sent as `preview` for the same reason as the symbolic branch: preview
    // is its only dialect that compiles what the build compiler accepts at
    // that version. `ISO-2` becomes `CSharp2`. `ISO-1`, and anything
    // unparsable for this mapping (`Experimental`, `abc`, `latest.1`,
    // `previewX`, `latest major`, `0`, `-1` - including major `1`, for which
    // Stryker has no enum member), yields null: no key is written, Stryker
    // keeps its own default and its own Roslyn compiles the sources as a
    // superset dialect. A null or empty fact (no resolved LangVersion) also
    // writes no key at all, so the config keeps exactly the shape it had
    // before #1541 and Stryker applies its own `latest` default.
    private static string? MutationLanguageVersion(string? languageVersion)
    {
        if (string.IsNullOrWhiteSpace(languageVersion))
        {
            return null;
        }

        string fact = languageVersion.Trim().ToLowerInvariant();
        if (fact is "default" or "latestmajor" or "latest" or "preview")
        {
            return "preview";
        }

        if (fact is "iso-2")
        {
            return "CSharp2";
        }

        if (fact is "iso-1")
        {
            return null;
        }

        string majorText = fact;
        string? minorText = null;
        int dot = fact.IndexOf('.', StringComparison.Ordinal);
        if (dot >= 0)
        {
            majorText = fact[..dot];
            minorText = fact[(dot + 1)..];
        }

        if (!int.TryParse(majorText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int major) || major <= 1)
        {
            return null;
        }

        if (major is 7 && minorText is "1" or "2" or "3")
        {
            return $"CSharp7_{minorText}";
        }

        return major switch
        {
            >= 15 => "preview",
            _ => $"CSharp{major.ToString(CultureInfo.InvariantCulture)}",
        };
    }
}
