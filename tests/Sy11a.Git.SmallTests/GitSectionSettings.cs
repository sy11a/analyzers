using Sy11a.Gate.Settings;
using Sy11a.Git.Settings;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The settings of a repository whose file holds the given <c>git</c> section, loaded through the real loader. Every small test
/// that needs loaded settings goes through <see cref="LoadFiles"/>, the one place that writes a repository and loads it.
/// </summary>
internal static class GitSectionSettings
{
    public const string SettingsFile = "sy11a-analyzers.json";

    public static GateSettings Load(string gitSection)
    {
        Dictionary<string, string> files = new(StringComparer.Ordinal)
        {
            [SettingsFile] = "{ \"schemaVersion\": 1, \"git\": " + gitSection + " }",
        };
        return LoadFiles(files);
    }

    /// <summary>
    /// Writes the files (repository-relative path to text) into a fresh temporary root, loads its settings and deletes it.
    /// </summary>
    public static GateSettings LoadFiles(IReadOnlyDictionary<string, string> files)
    {
        string root = Path.Combine(Path.GetTempPath(), "sy11a-git-section-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(root);
        try
        {
            foreach (KeyValuePair<string, string> file in files)
            {
                string physical = Path.Combine(root, file.Key);
                _ = Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
                File.WriteAllText(physical, file.Value);
            }

            GitSettingsLoad load = GitSettings.Load(new DiskSettingsRepository(root));
            return load.Settings ?? throw new InvalidOperationException("The git section did not load: " + load.Problem);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    public static GateSettings SquashOnly(bool value)
        => Load("{ \"squashOnly\": " + (value ? "true" : "false") + " }");

    public static GateSettings LocalOnly(params string[] globs)
        => Load("{ \"localOnlyFiles\": [" + Quoted(globs) + "] }");

    public static GateSettings Split(string[] code, string[] text)
        => Load("{ \"splitCodeAndText\": { \"code\": [" + Quoted(code) + "], \"text\": [" + Quoted(text) + "] } }");

    public static string Quoted(IEnumerable<string> values)
        => string.Join(", ", values.Select(static value => "\"" + value + "\""));
}
