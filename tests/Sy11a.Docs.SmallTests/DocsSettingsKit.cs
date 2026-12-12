using Sy11a.Docs.Cli;
using Sy11a.Gate.Settings;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// Loads the <c>docs</c> section through a view of a repository held in memory: the text of the settings file and the paths the repository holds.
/// </summary>
internal static class DocsSettingsKit
{
    public static SettingsLoadResult Load(string? json, params string[] existing)
        => SettingsLoader.Load(new MemoryRepository(json, existing), DocsSettings.Section);

    /// <summary>
    /// The text of a settings file whose <c>docs</c> section holds the given JSON object.
    /// </summary>
    public static string File(string docs) => """{"schemaVersion": 1, "docs": """ + docs + "}";

    /// <summary>
    /// The text of a settings file that sets one declared key (written as nested objects) to a JSON value.
    /// </summary>
    public static string FileWith(string key, string valueJson)
    {
        string[] segments = key.Split('.');
        string docs = valueJson;
        for (int i = segments.Length - 1; i >= 0; i--)
        {
            docs = "{\"" + segments[i] + "\": " + docs + "}";
        }

        return File(docs);
    }

    public static GateSettings Ok(string? json, params string[] existing)
    {
        SettingsLoadResult result = Load(json, existing);
        Assert.False(result.IsError, Describe(result));
        return result.Settings!;
    }

    public static SettingsError Single(string json, params string[] existing)
    {
        SettingsLoadResult result = Load(json, existing);
        Assert.True(result is { IsError: true, Settings: null }, "the load did not fail");
        return Assert.Single(result.Errors);
    }

    /// <summary>
    /// Loads the file with nothing but the defaults on disk, expects exactly one error at <paramref name="path"/> and, in its message, every part.
    /// </summary>
    public static SettingsError AssertSingleError(string json, string path, params string[] messageParts)
    {
        SettingsError error = Single(json);
        Assert.Equal(path, error.Path);
        Assert.All(messageParts, part => Assert.Contains(part, error.Message, StringComparison.Ordinal));
        return error;
    }

    private static string Describe(SettingsLoadResult result) => string.Join("; ", result.Errors.Select(e => e.Path + ": " + e.Message));

    private sealed class MemoryRepository(string? file, IEnumerable<string> paths) : ISettingsRepository
    {
        private readonly HashSet<string> _paths = new(paths, StringComparer.Ordinal);

        public string? ReadSettingsFile() => file;

        public bool Exists(string repositoryPath) => _paths.Contains(repositoryPath);
    }
}
