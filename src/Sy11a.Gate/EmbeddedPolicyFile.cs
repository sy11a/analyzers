using System.Reflection;
using System.Text.Json;

namespace Sy11a.Gate;

// Helpers shared by the package-policy readers (`RuleKinds`,
// `ProfileOptions`, `ProfileManifest`, `VariantOptions`, `HousePolicy`): the
// embedded-resource loading body, the once-only lazy behind every reader's
// `Embedded`, and the parse pipeline every reader's `Parse` walks — null
// check, wrapped document load, root-kind check, the reader's own step.
// Kept here so each reader pins the messages it shows and supplies only its
// reader step while the boilerplate is one place.
internal static class EmbeddedPolicyFile
{
    // Reads the embedded resource as a string. The `using` for both stream
    // and reader mirrors the previous per-reader copies; the
    // `InvalidOperationException` wording is identical too because the
    // readers pinned it.
    internal static string ReadText(Assembly assembly, string resourceName)
    {
        using Stream stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException("Embedded resource '" + resourceName + "' not found.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    // The once-only lazy behind a reader's `Embedded` property: parsed on
    // first use, from the bytes embedded at build time.
    // ExecutionAndPublication: naming the mode here keeps the once-only
    // guarantee explicit next to the `Lazy` that provides it, once for
    // every reader instead of once per reader.
    internal static Lazy<T> Singleton<T>(string resourceName, Func<string, T> parse)
        => new(() => parse(ReadText(typeof(T).Assembly, resourceName)), LazyThreadSafetyMode.ExecutionAndPublication);

    // The parse pipeline every policy reader's `Parse` is: refuse a null
    // input, load the document, check the root kind and hand the root to
    // the reader's step. Every refusal from a reader's `Parse` stays an
    // `InvalidDataException`, so callers have one exception type to expect;
    // the parser's own `JsonException` is wrapped, keeping its message as
    // the cause. `fileName` is the name the wrap message carries and each
    // reader pins its own. The step runs inside the `using`, so the
    // document is alive for it; the step's own exceptions - the reader's
    // `InvalidDataException`s and anything else it throws - pass through
    // untouched, because only the parse itself is wrapped.
    internal static T Parse<T>(
        string json,
        string fileName,
        JsonValueKind rootKind,
        string rootMessage,
        Func<JsonElement, T> read)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(read);
        using JsonDocument document = ParseDocument(json, fileName);
        JsonElement root = RequireRoot(document, rootKind, rootMessage);
        return read(root);
    }

    // The document load, and the only place a `JsonException` is wrapped:
    // a file that is not JSON at all is reported as such, with the parser's
    // message as the cause. The catch is around the load alone, so a
    // reader step that throws a `JsonException` of its own is not
    // mislabelled as a malformed file.
    private static JsonDocument ParseDocument(string json, string fileName)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(fileName + " is not valid JSON: " + ex.Message, ex);
        }
    }

    // Returns the root of `document` or throws `InvalidDataException`
    // carrying `message` verbatim. Every policy reader's `Parse` uses it
    // to keep its own wording while sharing the check.
    internal static JsonElement RequireRoot(JsonDocument document, JsonValueKind kind, string message)
    {
        JsonElement root = document.RootElement;
        if (root.ValueKind != kind)
        {
            throw new InvalidDataException(message);
        }
        return root;
    }

    // The array-file front door: `Parse` plus the sorted-entry walk in one
    // step — an array policy file is exactly that, so a reader whose whole
    // job is "the sorted entries" takes them with one call. A reader that
    // builds more around the walk composes `Parse` and `ReadSortedEntries`
    // itself instead.
    internal static List<TEntry> ParseSortedEntries<TEntry>(
        string json,
        string fileName,
        string rootMessage,
        string keysWord,
        Func<int, JsonElement, TEntry> readEntry,
        Func<TEntry, string> sortKey,
        Func<int, TEntry, string> describe)
    {
        return Parse(
            json,
            fileName,
            JsonValueKind.Array,
            rootMessage,
            root => ReadSortedEntries(root, readEntry, sortKey, keysWord, describe));
    }

    // The walk of an array-shaped policy file: one entry per element, in
    // file order, with each entry's key required to sort strictly after
    // the previous one (ordinal) — both duplicates and disorder fail the
    // parse instead of silently changing which entry a lookup finds. The
    // reader supplies its entry reader, the entry's sort key, the word its
    // error names the keys by ("ids", "keys") and how an error names the
    // entry, so every message is byte-identical with what the reader
    // pinned.
    internal static List<TEntry> ReadSortedEntries<TEntry>(
        JsonElement root,
        Func<int, JsonElement, TEntry> readEntry,
        Func<TEntry, string> sortKey,
        string keysWord,
        Func<int, TEntry, string> describe)
    {
        List<TEntry> entries = [with(root.GetArrayLength())];
        string? previous = null;
        int index = 0;
        foreach (JsonElement element in root.EnumerateArray())
        {
            TEntry entry = readEntry(index, element);
            string key = sortKey(entry);
            if (previous is not null && string.CompareOrdinal(previous, key) >= 0)
            {
                throw new InvalidDataException(
                    describe(index, entry)
                    + ": " + keysWord + " must strictly increase by ordinal, but '" + previous + "' does not sort before it.");
            }

            entries.Add(entry);
            previous = key;
            index++;
        }

        return entries;
    }
}
