using System.Text.Json;

namespace Sy11a.Git.Rules;

// The excludes of `.vscode/settings.json` behind SYG0116 (case 0010 R-070,
// C-13): the globs `files.exclude` and `search.exclude` map to `true`.
//
// The file is JSON with comments and trailing commas, as VS Code writes it.
// A glob counts only when its value is `true`: `false` and a when-clause
// object (`{"when": "$(basename).ts"}`) hide nothing. A key that is
// missing, or holds no object, gives no globs and is no problem of the file.
//
// VS Code's search inherits `files.exclude`: a directory the explorer hides
// is hidden from search as well, so search hides what either key hides.
//
// A glob is relative to the root (a leading `./` is dropped), its braces
// expand (`**/{bin,obj}`, nested too, at most 64 forms: a glob with more
// hides nothing), and each form is a git pathname glob. A glob hides a
// directory when it matches the directory or one of its ancestors, or when
// it is `X/**` and X does.
internal sealed class EditorExcludes
{
    // The largest file the rule reads: 1 MiB of text. A settings file is a
    // few hundred lines.
    private const int MaxLength = 1_048_576;

    // The most forms the braces of one glob expand to.
    private const int MaxExpansions = 64;

    private static readonly JsonDocumentOptions _options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = 64,
    };

    private readonly IReadOnlyList<string> _files;
    private readonly IReadOnlyList<string> _search;

    private EditorExcludes(IReadOnlyList<string> files, IReadOnlyList<string> search)
    {
        _files = files;
        _search = search;
    }

    // The excludes of the text. A text over the size limit, one that is no
    // JSON, or one whose root is no object throws a FormatException that
    // says why.
    public static EditorExcludes Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length > MaxLength)
        {
            throw new FormatException($"the file is over {MaxLength} characters");
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text, _options);
            JsonElement root = document.RootElement;
            if (root.ValueKind is not JsonValueKind.Object)
            {
                throw new FormatException($"the root of the file is {root.ValueKind}, not an object");
            }

            return new EditorExcludes(TrueGlobs(root, "files.exclude"), TrueGlobs(root, "search.exclude"));
        }
        catch (JsonException error)
        {
            throw new FormatException(error.Message, error);
        }
    }

    // Whether `files.exclude` hides the directory from the explorer.
    public bool FilesHides(string directory) => AnyHides(_files, directory);

    // Whether the directory is hidden from search: `search.exclude` hides
    // it, or `files.exclude` does and search inherits it.
    public bool SearchHides(string directory) => FilesHides(directory) || AnyHides(_search, directory);

    // The expanded globs of one key mapped to `true`.
    private static List<string> TrueGlobs(JsonElement root, string key)
    {
        List<string> globs = [];
        if (!root.TryGetProperty(key, out JsonElement map) || map.ValueKind is not JsonValueKind.Object)
        {
            return globs;
        }

        foreach (JsonProperty entry in map.EnumerateObject())
        {
            if (entry.Value.ValueKind is JsonValueKind.True)
            {
                globs.AddRange(Expand(entry.Name) ?? []);
            }
        }

        return globs;
    }

    // The forms of a glob once its braces expand, a leading `./` dropped;
    // null when there are more than the cap.
    private static List<string>? Expand(string glob)
    {
        string fromRoot = glob.StartsWith("./", StringComparison.Ordinal) ? glob[2..] : glob;
        List<string> forms = [];
        return BraceExpansion.Expand(fromRoot, forms, MaxExpansions) ? forms : null;
    }

    private static bool AnyHides(IReadOnlyList<string> globs, string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);

        return globs.Any(glob => Hides(glob, directory));
    }

    // Whether the glob hides the directory: it (or, for `X/**`, X) matches
    // the directory or one of its ancestors.
    private static bool Hides(string glob, string directory)
    {
        string? inside = glob.EndsWith("/**", StringComparison.Ordinal) ? glob[..^3] : null;
        string current = directory;
        while (current.Length > 0)
        {
            if (Wildmatch.IsMatch(glob, current) || (inside is not null && Wildmatch.IsMatch(inside, current)))
            {
                return true;
            }

            current = GeneratedSet.DirectoryOf(current);
        }

        return false;
    }
}
