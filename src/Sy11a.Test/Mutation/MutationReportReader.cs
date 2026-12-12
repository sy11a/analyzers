using System.Text.Json;
using Sy11a.Gate;

namespace Sy11a.Test.Mutation;

// The mutation-testing-elements JSON schema's reader (case 0002 M4, T42).
// Stryker 5.0.0 writes `<out>/reports/mutation-report.json` with `files`
// (path -> `{ source, mutants[] }`), `testFiles` (path -> `{ tests[] }`)
// and a `config` block. The reader is pure over its input - no file I/O,
// no reflection-based serialization for the model (per the brief: use
// `JsonDocument`); the public types `MutationRunResult` and `MutantResult`
// are the contract T43 and T44 build on, so their names and shapes are
// stable. A malformed JSON (missing `files`, a `mutants[]` of the wrong
// kind, an absent `location`, ...) is a `JsonException` so the caller
// maps it to exit 2; the brief ruled out `KeyNotFoundException` and
// `InvalidOperationException` from a `GetProperty` that has nothing to
// fall back on.
internal static class MutationReportReader
{
    // Parses the JSON text into a typed model (R-091). A missing or
    // wrong-kind `files`, `mutants`, `location`, line, column or
    // `testFiles` throws a `JsonException` so the runner surfaces exit 2
    // (R-090's tool-failure path): a malformed report is a tool failure,
    // not a soft skip. Stryker 5.0.0 always writes every one of those
    // fields, so anything else is a stray on disk and is treated as
    // malformed.
    public static MutationRunResult Read(
        string json,
        string testProject,
        string productionProject,
        string tier,
        string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(testProject);
        ArgumentNullException.ThrowIfNull(productionProject);
        ArgumentNullException.ThrowIfNull(tier);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException("the mutation report root must be a JSON object");
        }

        JsonElement files = ReadRequiredObject(root, "files");
        JsonElement testFiles = ReadOptionalObject(root, "testFiles");

        Dictionary<string, string> testNamesById = ReadTestNames(testFiles);

        List<MutantResult> mutants = [];
        foreach (JsonProperty entry in files.EnumerateObject())
        {
            string rawPath = entry.Name;
            JsonElement fileElement = entry.Value;
            if (fileElement.ValueKind is not JsonValueKind.Object)
            {
                continue;
            }

            string source = ReadOptionalString(fileElement, "source") ?? string.Empty;
            if (!fileElement.TryGetProperty("mutants", out JsonElement mutantsElement)
                || mutantsElement.ValueKind is not JsonValueKind.Array)
            {
                throw new JsonException(
                    $"file entry '{rawPath}' has no `mutants` array (or it is not an array)");
            }

            string repoRelativePath = ToRepoRelativePath(rawPath, repositoryRoot);
            foreach (JsonElement mutantElement in mutantsElement.EnumerateArray())
            {
                MutantResult? result = ReadMutant(mutantElement, source, repoRelativePath, testNamesById);
                if (result is not null)
                {
                    mutants.Add(result);
                }
            }
        }

        return new MutationRunResult(testProject, productionProject, tier, mutants);
    }

    private static Dictionary<string, string> ReadTestNames(JsonElement testFiles)
    {
        Dictionary<string, string> names = [with(StringComparer.Ordinal)];
        if (testFiles.ValueKind is JsonValueKind.Undefined)
        {
            return names;
        }

        foreach (JsonProperty entry in testFiles.EnumerateObject())
        {
            if (entry.Value.ValueKind is not JsonValueKind.Object)
            {
                continue;
            }

            if (!entry.Value.TryGetProperty("tests", out JsonElement tests)
                || tests.ValueKind is not JsonValueKind.Array)
            {
                continue;
            }

            foreach (JsonElement test in tests.EnumerateArray())
            {
                if (test.ValueKind is not JsonValueKind.Object)
                {
                    continue;
                }

                string? id = ReadOptionalString(test, "id");
                string? name = ReadOptionalString(test, "name");
                if (id is not null && name is not null)
                {
                    names[id] = name;
                }
            }
        }

        return names;
    }

    private static MutantResult? ReadMutant(
        JsonElement mutantElement,
        string source,
        string repoRelativePath,
        IReadOnlyDictionary<string, string> testNamesById)
    {
        if (mutantElement.ValueKind is not JsonValueKind.Object)
        {
            return null;
        }

        if (!mutantElement.TryGetProperty("location", out JsonElement location)
            || location.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException(
                $"mutant in '{repoRelativePath}' has no `location` object");
        }

        (int StartLine, int StartColumn) = ReadPosition(location, "start");
        (int EndLine, int EndColumn) = ReadPosition(location, "end");
        string status = ReadOptionalString(mutantElement, "status") ?? string.Empty;
        string mutator = ReadOptionalString(mutantElement, "mutatorName") ?? string.Empty;
        string replacement = ReadOptionalString(mutantElement, "replacement") ?? string.Empty;
        string originalText = CutOriginalText(source, StartLine, StartColumn, EndLine, EndColumn);
        List<string> coveringTests = ReadCoveringTests(mutantElement, testNamesById);

        return new MutantResult(
            repoRelativePath,
            StartLine,
            StartColumn,
            EndLine,
            EndColumn,
            status,
            mutator,
            originalText,
            replacement,
            coveringTests);
    }

    private static (int Line, int Column) ReadPosition(JsonElement location, string key)
    {
        if (!location.TryGetProperty(key, out JsonElement side) || side.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException($"mutant location has no '{key}' object");
        }

        int line = ReadInt(side, "line");
        int column = ReadInt(side, "column");
        return (line, column);
    }

    private static int ReadInt(JsonElement parent, string key)
    {
        if (!parent.TryGetProperty(key, out JsonElement value) || value.ValueKind is not JsonValueKind.Number)
        {
            throw new JsonException(
                $"mutant location has no number '{key}' (or it is not a number)");
        }

        return value.TryGetInt32(out int n)
            ? n
            : throw new JsonException(
                $"mutant location '{key}' is out of int32 range");
    }

    private static string? ReadOptionalString(JsonElement parent, string key)
    {
        if (!parent.TryGetProperty(key, out JsonElement value) || value.ValueKind is not JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }

    private static List<string> ReadCoveringTests(JsonElement parent, IReadOnlyDictionary<string, string> testNamesById)
    {
        List<string> names = [];
        if (!parent.TryGetProperty("coveredBy", out JsonElement coveredBy)
            || coveredBy.ValueKind is not JsonValueKind.Array)
        {
            return names;
        }

        foreach (JsonElement idElement in coveredBy.EnumerateArray())
        {
            if (idElement.ValueKind is not JsonValueKind.String)
            {
                continue;
            }

            string? id = idElement.GetString();
            if (id is null)
            {
                continue;
            }

            string name = testNamesById.TryGetValue(id, out string? resolved) ? resolved : id;
            if (!names.Contains(name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    // Stryker's `source` is the original file text. Stryker 5.0.0 keeps
    // CRLF as-is: the `\r` at the end of a line is part of the line
    // content, not the line break. The line break is exactly `\n`. The
    // mutant's span (1-based line, 1-based column) is converted to a
    // 0-based inclusive character range: the start char is at `(line-1)`
    // line breaks plus `(column-1)` chars; the end char is the last char
    // of the end line, at `(endLine-1)` line breaks plus `(endColumn-1)`
    // chars minus 1 (because the end column is one past the last
    // character).
    private static string CutOriginalText(string source, int startLine, int startColumn, int endLine, int endColumn)
    {
        if (startLine <= 0 || startColumn <= 0 || endLine <= 0 || endColumn <= 0 || source.Length is 0)
        {
            return string.Empty;
        }

        int startOffset = SourceIndexOf(source, startLine, startColumn);
        int endOffset = SourceIndexOf(source, endLine, endColumn) - 1;
        if (startOffset < 0 || endOffset < startOffset || endOffset >= source.Length)
        {
            return string.Empty;
        }

        return source[startOffset..(endOffset + 1)];
    }

    // 0-based offset of the (line, column) character: `(line-1)` newlines
    // plus `(column-1)` chars. Column 1 is the first char of the line.
    private static int SourceIndexOf(string source, int line, int column)
    {
        int offset = 0;
        for (int currentLine = 1; currentLine < line; currentLine++)
        {
            int newline = source.IndexOf('\n', offset, StringComparison.Ordinal);
            if (newline < 0)
            {
                return -1;
            }

            offset = newline + 1;
        }

        return offset + (column - 1);
    }

    // Stryker's `files` keys are absolute paths (the file's path on disk
    // when the run started). The model wants repo-relative forward
    // slashes; `PathHelper.ToRepoRelative` does exactly that.
    private static string ToRepoRelativePath(string rawPath, string repositoryRoot)
    {
        if (string.IsNullOrEmpty(repositoryRoot))
        {
            return rawPath.Replace('\\', '/');
        }

        return PathHelper.ToRepoRelative(rawPath, repositoryRoot);
    }

    private static JsonElement ReadRequiredObject(JsonElement parent, string key)
    {
        if (!parent.TryGetProperty(key, out JsonElement value) || value.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException(
                $"the mutation report has no '{key}' object (or it is not an object)");
        }

        return value;
    }

    // An absent `testFiles` is tolerated: a Stryker run with every
    // mutant killed or no mutants selected can write a report with no
    // test entries. A wrong-kind value (string, array, number, ...) is
    // a malformed report and surfaces a `JsonException` (R-090's
    // tool-failure path).
    private static JsonElement ReadOptionalObject(JsonElement parent, string key)
    {
        if (!parent.TryGetProperty(key, out JsonElement value))
        {
            return default;
        }

        if (value.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException(
                $"the mutation report's '{key}' must be an object (was {value.ValueKind})");
        }

        return value;
    }
}
