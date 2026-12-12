using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// A hand-built <see cref="RunContext"/> for SYG0109: changed paths with a status, the text of files at the base and at the head.
/// </summary>
internal static class OwnedFilesRuleTestSupport
{
    public const string BaseSha = "base";

    public const string HeadSha = "head";

    public const string LegislatorManifest = "docs/ai/manifest.json";

    public static RunContext Context(
        IEnumerable<ChangedPath> changed,
        IReadOnlyDictionary<string, string> files,
        bool releasePlease,
        string branch = "feature/x",
        string title = "fix: x",
        string? readFailsWith = null)
    {
        List<ChangedPath> paths = [.. changed];
        RunContext context = TypeRuleTestSupport.Context(title, [], branch);
        FakeGitReader git = new() { Files = files, ReadFailsWith = readFailsWith };
        return context with
        {
            Change = context.Change with { ChangedPaths = paths },
            Git = git,
            ReleasePlease = releasePlease,
        };
    }

    public static ChangedPath Modified(string path) => new(path, 'M');

    public static ChangedPath Added(string path) => new(path, 'A');

    public static Dictionary<string, string> Both(Dictionary<string, string> files, string path, string baseText, string headText)
    {
        files[BaseSha + ":" + path] = baseText;
        files[HeadSha + ":" + path] = headText;
        return files;
    }

    public static Dictionary<string, string> Empty() => [with(StringComparer.Ordinal)];

    public static string LegislatorJson(string? version, params string[] owned)
    {
        string list = string.Join(", ", owned.Select(static path => "\"" + path + "\""));
        string versionPart = version is null ? string.Empty : "\"legislatorVersion\": \"" + version + "\", ";
        return "{ " + versionPart + "\"ownedFiles\": [" + list + "] }";
    }

    /// <summary>
    /// A manifest whose <c>legislatorVersion</c> is the JSON literal as given (an integer, a fraction, a bool).
    /// </summary>
    public static string LegislatorRaw(string versionLiteral, params string[] owned)
    {
        string list = string.Join(", ", owned.Select(static path => "\"" + path + "\""));
        return "{ \"legislatorVersion\": " + versionLiteral + ", \"ownedFiles\": [" + list + "] }";
    }
}
