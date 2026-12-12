using System.Globalization;
using System.Text.Json;

namespace Sy11a.Gate.Settings;

// The strict reader of the repository-owned settings file (decision 0010).
// The repository owns the file and writes it; the gate reads it and refuses
// what it cannot read. A file that is not there means the defaults, and a
// file with a problem means the gate stops: a typo never loosens a setting
// silently.
//
// The loader reads through a view of the repository and never touches the
// disk itself, so a gate decides what the gate sees: the tracked files of
// the git index, or the working tree.
public static class SettingsLoader
{
    // The file is read strictly: a comment, a trailing comma and a repeated
    // key are hand edits that hide a value, so the reader refuses them
    // instead of guessing which one the repository meant.
    private static readonly JsonDocumentOptions _options = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        AllowDuplicateProperties = false,
    };

    // The backstop of the walkers: the same options, with a repeated key
    // allowed, so the walkers can name the key and its path. A repeated key
    // the walkers do not visit still fails the strict parse above.
    private static readonly JsonDocumentOptions _repeatedKeyOptions = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        AllowDuplicateProperties = true,
    };

    // The entry point: the gate hands the loader the view of the repository
    // it reads through. A file the view cannot read is one problem of the
    // file, not a reason to read a file of the machine instead.
    public static SettingsLoadResult Load(ISettingsRepository repository, SettingsSection section)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(section);

        try
        {
            return Read(repository, section);
        }
        catch (InvalidDataException ex)
        {
            // The view refuses a path of the settings file that is not a
            // file. The message of the exception says what the path is, so
            // it is not repeated here.
            return SettingsLoadResult.Failed(new SettingsError("$", ex.Message));
        }
        catch (IOException)
        {
            return SettingsLoadResult.Failed(new SettingsError("$", Unreadable()));
        }
        catch (UnauthorizedAccessException)
        {
            return SettingsLoadResult.Failed(new SettingsError("$", Unreadable()));
        }
    }

    // The overload for the callers that have no view of their own: the
    // working tree of the repository root is the view.
    public static SettingsLoadResult Load(string repositoryRoot, SettingsSection section)
        => Load(new DiskSettingsRepository(repositoryRoot), section);

    // The file of the view, or the defaults when the repository holds none.
    private static SettingsLoadResult Read(ISettingsRepository repository, SettingsSection section)
    {
        string? json = repository.ReadSettingsFile();
        if (json is null)
        {
            // No file means the defaults: a repository never has to ship one.
            return SettingsLoadResult.Ok(GateSettings.Defaults(section));
        }

        return ReadJson(json, repository, section);
    }

    // The text of the file, read as JSON.
    private static SettingsLoadResult ReadJson(string json, ISettingsRepository repository, SettingsSection section)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json, _options);
            return ReadEnvelope(document.RootElement, repository, section);
        }
        catch (JsonException ex)
        {
            // A file the strict parse refused may be refused only for a
            // repeated key; the walkers then name the key and its path.
            SettingsLoadResult? repeated = ReadRepeatedKeys(json, repository, section);
            if (repeated is not null)
            {
                return repeated;
            }

            // The reader counts the lines and the bytes of a file from zero;
            // a human counts them from one. The message of the exception
            // repeats the zero-based line, so it is not repeated here.
            long line = (ex.LineNumber ?? 0) + 1;
            long position = (ex.BytePositionInLine ?? 0) + 1;
            return SettingsLoadResult.Failed(new SettingsError(
                "$",
                "The settings file is not valid JSON at line " + line.ToString(CultureInfo.InvariantCulture) +
                ", position " + position.ToString(CultureInfo.InvariantCulture) + "."));
        }
    }

    // The problems the walkers find in a file whose only syntax problem is a
    // repeated key, or null when the lenient parse fails as well or the
    // walkers find nothing (the strict message then stands).
    private static SettingsLoadResult? ReadRepeatedKeys(string json, ISettingsRepository repository, SettingsSection section)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json, _repeatedKeyOptions);
            SettingsLoadResult result = ReadEnvelope(document.RootElement, repository, section);
            return result.IsError ? result : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The envelope of the file and the section of the gate. A file with a
    // problem yields no settings at all: a gate never runs on a half-read
    // file.
    private static SettingsLoadResult ReadEnvelope(JsonElement root, ISettingsRepository repository, SettingsSection section)
    {
        SettingsFileReader reader = new(root, section, repository);
        reader.Read();
        if (reader.Errors.Count > 0)
        {
            return SettingsLoadResult.Failed(reader.Errors);
        }

        return SettingsLoadResult.Ok(new GateSettings(section, reader.Values));
    }

    // The message of a file the view cannot read. The path of the file is
    // not in the message: the loader reads through a view and does not know
    // where the repository lives.
    private static string Unreadable() => "The settings file '" + SettingsFile.FileName + "' could not be read.";
}
