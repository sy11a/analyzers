using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sy11a.Git.Rules;

// The files a change must not edit by hand (case 0010 R-062).
//
// Two tools write files of a repository: release-please writes the
// changelog, the release manifest, the versions it bumps, the whole of
// an extra file of another type and the annotated lines of a generic
// extra file, and the legislator writes the files its
// `docs/ai/manifest.json` lists in `ownedFiles`. A hand edit of one of
// them is written over by the next run of the tool, or makes the next
// release wrong.
//
// The reads here are pure: they take the text of a file and give the
// paths or the values the text holds. A file that is no JSON, or a JSON
// of a shape the tool does not write, is a JsonException: the rule that
// reads it turns it into a problem that ends the run and fails closed (exit 2).
internal static partial class OwnedFiles
{
    private const string DefaultChangelogPath = "CHANGELOG.md";

    // The key of the version of the legislator in its manifest.
    private const string VersionKey = "legislatorVersion";

    // The key of the files the legislator owns in its manifest.
    private const string OwnedFilesKey = "ownedFiles";

    private static readonly string[] _fixedPaths =
    [
        "CHANGELOG.md",
        ".release-please-manifest.json",
        ".release-please/manifest.json",
    ];

    // The type of an extra file that release-please writes on its
    // annotated lines only.
    private const string GenericType = "generic";

    // The marker of a line release-please writes.
    private const string MarkerPrefix = "x-release-please-";

    // The marker that closes a block of annotated lines.
    private const string EndMarker = "x-release-please-end";

    // The prefix of a marker that opens a block of annotated lines: a
    // start marker is `x-release-please-start-` followed by one of the
    // scopes release-please reads (`start-version`, `start-major`,
    // `start-minor`, `start-patch`, `start-date` and `start-version-date`).
    private const string StartMarkerPrefix = "x-release-please-start-";

    // The element of a version, with or without attributes: a
    // `<Version Condition="...">1.2.3</Version>` is a version too, a
    // `<VersionPrefix>` and a `<PackageVersion>` are not.
    [GeneratedRegex(@"<Version(?:\s[^>]*)?>(?<value>[^<]*)</Version>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex VersionPattern { get; }

    [GeneratedRegex(StartMarkerPrefix + "(?:" + MarkerScopes + ")", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex StartMarkerPattern { get; }

    // The scopes of the markers of the generic updater of release-please
    // 17.11.2 (build/src/updaters/generic.js: INLINE_UPDATE_REGEX and
    // BLOCK_START_REGEX name the same six).
    private const string MarkerScopes = "major|minor|patch|version-date|version|date";

    // An inline marker: a line that release-please writes on its own. Its
    // updater tests the inline marker first, and inside a block it does not
    // test the end marker of such a line, so a line that holds an inline
    // marker and a start or an end marker is a line the two readers could
    // read differently: the text is refused (see `AddAnnotatedLine`).
    [GeneratedRegex(MarkerPrefix + "(?:" + MarkerScopes + ")", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex InlineMarkerPattern { get; }

    // The paths release-please owns, split by how it owns them (case
    // 0010 R-062, spec C-9).
    //
    // A whole file is written whole by release-please: the changelog,
    // the two manifests and an extra file of another type (json, xml,
    // yaml, toml, ...). A generic extra file is written on its
    // annotated lines only, so it is owned on those lines: as a whole
    // file it made every dependency edit of the csproj files of this
    // repository a finding.
    //
    // An extra file with a glob is a pattern: it owns the files it
    // names, the way the config writes it, relative to its package (or
    // to the root of the repository when its path starts with a `/`).
    //
    // The five lists hold no duplicate and are compared as ordinal.
    // The `Paths` list holds every path and every pattern in the order
    // the config names them, the four others the paths of their kind.
    public static ReleasePleaseOwned ReleasePleasePaths(string? configJson)
    {
        ConfigPaths paths = new();
        paths.Paths.AddRange(_fixedPaths);
        paths.WholeFiles.AddRange(_fixedPaths);

        if (configJson is not null)
        {
            AddConfigPaths(paths, configJson);
        }

        return new ReleasePleaseOwned(
            paths.WholeFiles.Distinct(StringComparer.Ordinal).ToList(),
            paths.GenericFiles.Distinct(StringComparer.Ordinal).ToList(),
            paths.WholeGlobs.Distinct(StringComparer.Ordinal).ToList(),
            paths.GenericGlobs.Distinct(StringComparer.Ordinal).ToList(),
            paths.Paths.Distinct(StringComparer.Ordinal).ToList());
    }

    // The lines of a text that release-please writes (case 0010 R-062,
    // spec C-9).
    //
    // A generic extra file is written on its annotated lines only: a
    // line that holds an `x-release-please-` marker (an inline marker,
    // a start marker or an end marker) and the lines of a block between
    // a `x-release-please-start-...` line and the next
    // `x-release-please-end` line. The lines are the text without their
    // line ending, in order.
    //
    // A start without an end, an end without a start and a start inside
    // a block are unbalanced: the text is a FormatException, and the
    // rule that reads it ends the run and fails closed (exit 2).
    public static IReadOnlyList<string> AnnotatedRegion(string? text)
    {
        if (text is null)
        {
            return [];
        }

        List<string> region = [];
        bool inBlock = false;
        int number = 0;
        foreach (string line in SplitLines(text))
        {
            number++;
            inBlock = AddAnnotatedLine(region, line, number, inBlock);
        }

        if (inBlock)
        {
            throw new FormatException("an annotation starts a block that no end marker closes");
        }

        return region;
    }

    // The lines of a text that hold a marker, in order: the region of a
    // text whose markers are unbalanced, which no balanced text
    // equals.
    public static IReadOnlyList<string> MarkerLines(string? text)
    {
        if (text is null)
        {
            return [];
        }

        List<string> lines = [];
        foreach (string line in SplitLines(text))
        {
            if (HoldsMarker(line))
            {
                lines.Add(line);
            }
        }

        return lines;
    }

    public static IReadOnlyList<string> VersionValues(string? text)
    {
        if (text is null)
        {
            return [];
        }

        List<string> values = [];
        foreach (Match match in VersionPattern.Matches(text))
        {
            values.Add(match.Groups["value"].Value);
        }

        return values;
    }

    // The manifest of the legislator: the files it owns and the version
    // of the legislator that wrote them.
    //
    // A missing file holds no owned file and no version: it is no
    // manifest. A manifest of a wrong shape is a JsonException:
    // the rule that reads it cannot know what the legislator owns, and
    // it fails closed (exit 2).
    public static LegislatorManifest Manifest(string? json)
    {
        if (json is null)
        {
            return new LegislatorManifest([], Version: null);
        }

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException("the legislator manifest must be an object");
        }

        return new LegislatorManifest(OwnedFilesOf(root), VersionOf(root));
    }

    // Whether the head raises the version of the base: true when the
    // head is a higher version, false when it is the same or a lower
    // one, and null when a version does not parse and the answer is
    // unknown. A plain integer is compared as an integer; a dotted
    // version is compared as a System.Version. When the two forms meet,
    // the integer n stands for n.0.
    //
    // The two versions are compared and nothing else: a base that names
    // no version is no raise, because the manifest was there and the
    // change edits what the legislator owns by hand. A base with no
    // manifest at all is a first install, and the rule decides it (case
    // 0010 R-062, spec C-8).
    public static bool? IsVersionRaise(string? baseVersion, string? headVersion)
    {
        if (baseVersion is null)
        {
            return false;
        }

        if (!TryParseVersion(headVersion, out ParsedVersion? head)
            || head is null)
        {
            return null;
        }

        if (!TryParseVersion(baseVersion, out ParsedVersion? baseParsed)
            || baseParsed is null)
        {
            return null;
        }

        return CompareVersions(head.Value, baseParsed.Value) > 0;
    }

    // Whether the text is a version: a plain non-negative integer or a
    // dotted System.Version. A leading `v` is the tag of a version and
    // not part of it.
    public static bool IsVersion(string? text)
        => TryParseVersion(text, out _);

    private static List<string> OwnedFilesOf(JsonElement root)
    {
        if (!root.TryGetProperty(OwnedFilesKey, out JsonElement owned))
        {
            return [];
        }

        if (owned.ValueKind is not JsonValueKind.Array)
        {
            throw new JsonException($"the {OwnedFilesKey} of the legislator manifest must be an array");
        }

        List<string> paths = [];
        foreach (JsonElement file in owned.EnumerateArray())
        {
            if (file.ValueKind is not JsonValueKind.String)
            {
                throw new JsonException($"an entry of the {OwnedFilesKey} of the legislator manifest must be a string");
            }

            paths.Add(NormalizePath(file.GetString() ?? string.Empty, "an owned file"));
        }

        return paths;
    }

    private static string? VersionOf(JsonElement root)
    {
        if (!root.TryGetProperty(VersionKey, out JsonElement version))
        {
            return null;
        }

        if (version.ValueKind is JsonValueKind.Number)
        {
            if (!version.TryGetInt64(out long number) || number < 0)
            {
                throw new JsonException($"the {VersionKey} of the legislator manifest must be a non-negative integer");
            }

            return number.ToString(CultureInfo.InvariantCulture);
        }

        if (version.ValueKind is not JsonValueKind.String)
        {
            throw new JsonException($"the {VersionKey} of the legislator manifest must be a string or a non-negative integer");
        }

        return version.GetString();
    }

    // The version the text holds: a plain non-negative integer or a
    // dotted System.Version; a text that is no version is no version.
    // A leading `v` is the tag of a version and not part of it.
    private static bool TryParseVersion(string? text, out ParsedVersion? version)
    {
        version = null;
        if (text is null)
        {
            return false;
        }

        string trimmed = text.Trim();
        if (trimmed.StartsWith('v', StringComparison.Ordinal))
        {
            trimmed = trimmed[1..];
        }

        if (long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out long integer)
            && integer >= 0)
        {
            version = new ParsedVersion(integer, Dotted: null);
            return true;
        }

        if (!Version.TryParse(trimmed, out Version? dotted))
        {
            return false;
        }

        version = new ParsedVersion(0, dotted);
        return true;
    }

    private static int CompareVersions(ParsedVersion left, ParsedVersion right)
    {
        if (left.Dotted is null && right.Dotted is null)
        {
            return left.Integer.CompareTo(right.Integer);
        }

        if (left.Dotted is null)
        {
            return CompareIntegerToDotted(left.Integer, right.Dotted!);
        }

        if (right.Dotted is null)
        {
            return -CompareIntegerToDotted(right.Integer, left.Dotted!);
        }

        return left.Dotted.CompareTo(right.Dotted);
    }

    private static int CompareIntegerToDotted(long integer, Version dotted)
    {
        if (integer > int.MaxValue)
        {
            return 1;
        }

        return new Version((int)integer, 0).CompareTo(dotted);
    }

    // The paths of a release-please config: the packages it names and
    // the defaults of its root.
    //
    // A config without packages is the root package: it owns the
    // changelog and the extra files the config names.
    //
    // The root of a config holds the defaults of every package (case
    // 0010 R-062): the `extra-files` and the `changelog-path` a
    // package that sets neither of its own inherits.
    private static void AddConfigPaths(ConfigPaths paths, string configJson)
    {
        using JsonDocument document = JsonDocument.Parse(configJson);
        JsonElement root = document.RootElement;
        if (root.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException("the release-please config must be an object");
        }

        IReadOnlyList<ExtraFile> defaultExtraFiles = ExtraFilesOf(root, whenAbsent: []);
        ChangelogPath defaultChangelog = ChangelogPathOf(root, whenAbsent: null);

        if (!root.TryGetProperty("packages", out JsonElement packages))
        {
            AddPackagePaths(paths, root, ".", defaultExtraFiles, defaultChangelog);
            return;
        }

        if (packages.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException("the packages of the release-please config must be an object");
        }

        foreach (JsonProperty package in packages.EnumerateObject())
        {
            AddPackagePaths(paths, package.Value, package.Name, defaultExtraFiles, defaultChangelog);
        }
    }

    // The paths of a package: its changelog, which release-please
    // writes whole, and its extra files, which it writes whole or on
    // their annotated lines.
    private static void AddPackagePaths(
        ConfigPaths paths,
        JsonElement package,
        string packageName,
        IReadOnlyList<ExtraFile> defaultExtraFiles,
        ChangelogPath defaultChangelog)
    {
        if (package.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException($"the package '{packageName}' must be an object");
        }

        string packagePath = NormalizePath(packageName, "a release-please path");
        ChangelogPath changelog = ChangelogPathOf(package, defaultChangelog);
        string changelogPath = changelog.RootRelative ? changelog.Path : JoinPaths(packagePath, changelog.Path);
        paths.Paths.Add(changelogPath);
        paths.WholeFiles.Add(changelogPath);
        AddExtraFiles(paths, package, packagePath, defaultExtraFiles);
    }

    // The changelog of a package: the one it names, the one of the root
    // it inherits, or the default one.
    //
    // A path that starts with a `/` is relative to the root of the
    // repository; every other path is relative to the package.
    private static ChangelogPath ChangelogPathOf(JsonElement config, ChangelogPath? whenAbsent)
    {
        if (!config.TryGetProperty("changelog-path", out JsonElement changelog))
        {
            return whenAbsent ?? new ChangelogPath(DefaultChangelogPath, RootRelative: false);
        }

        if (changelog.ValueKind is not JsonValueKind.String)
        {
            throw new JsonException("the changelog-path of a package must be a string");
        }

        string path = changelog.GetString() ?? string.Empty;
        return new ChangelogPath(NormalizePath(path, "a release-please path"), IsRootRelative(path));
    }

    // The extra files of a package: the ones it names, or the ones of
    // the root when it names none.
    //
    // A path that starts with a `/` is relative to the root of the
    // repository; every other path is relative to the package.
    private static void AddExtraFiles(
        ConfigPaths paths,
        JsonElement package,
        string packagePath,
        IReadOnlyList<ExtraFile> defaultExtraFiles)
    {
        foreach (ExtraFile file in ExtraFilesOf(package, defaultExtraFiles))
        {
            string path = file.RootRelative ? file.Path : JoinPaths(packagePath, file.Path);
            paths.Paths.Add(path);
            if (file.Glob)
            {
                if (file.Generic)
                {
                    paths.GenericGlobs.Add(path);
                }
                else
                {
                    paths.WholeGlobs.Add(path);
                }

                continue;
            }

            if (file.Generic)
            {
                paths.GenericFiles.Add(path);
            }
            else
            {
                paths.WholeFiles.Add(path);
            }
        }
    }

    // The extra files a config names: the ones it holds, or the ones
    // given when it holds none.
    private static IReadOnlyList<ExtraFile> ExtraFilesOf(JsonElement config, IReadOnlyList<ExtraFile> whenAbsent)
    {
        if (!config.TryGetProperty("extra-files", out JsonElement extraFiles))
        {
            return whenAbsent;
        }

        if (extraFiles.ValueKind is not JsonValueKind.Array)
        {
            throw new JsonException("the extra-files of a package must be an array");
        }

        List<ExtraFile> files = [];
        foreach (JsonElement extraFile in extraFiles.EnumerateArray())
        {
            files.Add(ExtraFileOf(extraFile));
        }

        return files;
    }

    // An extra file of a config: its path (a pattern when the config
    // sets `glob`), whether the path is relative to the root of the
    // repository, and how release-please writes the file.
    private static ExtraFile ExtraFileOf(JsonElement extraFile)
    {
        if (extraFile.ValueKind is JsonValueKind.String)
        {
            string path = extraFile.GetString() ?? string.Empty;
            return new ExtraFile(NormalizePath(path, "a release-please path"), IsRootRelative(path), Glob: false, Generic: true);
        }

        if (extraFile.ValueKind is JsonValueKind.Object
            && extraFile.TryGetProperty("path", out JsonElement pathElement)
            && pathElement.ValueKind is JsonValueKind.String)
        {
            string path = pathElement.GetString() ?? string.Empty;
            return new ExtraFile(NormalizePath(path, "a release-please path"), IsRootRelative(path), IsGlob(extraFile), IsGeneric(extraFile));
        }

        throw new JsonException("an extra file must be a path or an object with a path");
    }

    // Whether a path is relative to the root of the repository: a path
    // that starts with a `/` is.
    private static bool IsRootRelative(string path)
        => path.StartsWith('/', StringComparison.Ordinal);

    // Whether an extra file is a pattern: the config sets `glob` to
    // true.
    private static bool IsGlob(JsonElement extraFile)
    {
        if (!extraFile.TryGetProperty("glob", out JsonElement glob))
        {
            return false;
        }

        if (glob.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
        {
            throw new JsonException("the glob of an extra file must be a boolean");
        }

        return glob.ValueKind is JsonValueKind.True;
    }

    // Whether release-please writes an extra file on its annotated
    // lines only: the type of an extra file is `generic` by default, so
    // a string entry, an object without a `type` and an object with the
    // type `generic` are generic. Every other type (json, xml, yaml,
    // toml, ...) is a whole file.
    private static bool IsGeneric(JsonElement extraFile)
    {
        if (extraFile.ValueKind is JsonValueKind.String)
        {
            return true;
        }

        if (!extraFile.TryGetProperty("type", out JsonElement type))
        {
            return true;
        }

        if (type.ValueKind is not JsonValueKind.String)
        {
            throw new JsonException("the type of an extra file must be a string");
        }

        return string.Equals(type.GetString(), GenericType, StringComparison.Ordinal);
    }

    // The line added to the region of a text, and the state of the
    // block after it: a line that opens a block opens it, a line that
    // closes a block closes it, and a line inside a block belongs to
    // the region.
    private static bool AddAnnotatedLine(List<string> region, string line, int number, bool inBlock)
    {
        bool starts = HoldsStart(line);
        bool ends = HoldsEnd(line);
        bool inline = InlineMarkerPattern.IsMatch(line);

        ThrowIfAmbiguous(number, inline, starts, ends);

        if (inline)
        {
            region.Add(line);
            return inBlock;
        }

        if (starts && inBlock)
        {
            throw new FormatException(
                $"the annotation of the line {number.ToString(CultureInfo.InvariantCulture)} starts a block inside another block");
        }

        if (ends && !inBlock && !starts)
        {
            throw new FormatException(
                $"the annotation of the line {number.ToString(CultureInfo.InvariantCulture)} ends a block that no start opens");
        }

        if (starts)
        {
            region.Add(line);
            return true;
        }

        if (ends)
        {
            region.Add(line);
            return false;
        }

        if (inBlock || HoldsMarker(line))
        {
            region.Add(line);
        }

        return inBlock;
    }

    // release-please reads an inline line as an inline line whatever else it
    // holds, and does not look for the end marker of a start line. A line
    // where the markers disagree is read one way by it and another by this
    // rule, so the rule refuses the text instead of picking a reading: it
    // fails closed (exit 2).
    private static void ThrowIfAmbiguous(int number, bool inline, bool starts, bool ends)
    {
        if (!((inline && (starts || ends)) || (starts && ends)))
        {
            return;
        }

        throw new FormatException(
            $"the line {number.ToString(CultureInfo.InvariantCulture)} holds markers that release-please and this check could read differently (an inline marker with a start or an end marker, or a start with an end)");
    }

    // The lines of a text, without their line ending.
    private static IEnumerable<string> SplitLines(string text)
    {
        foreach (string line in text.Split('\n'))
        {
            yield return line.EndsWith('\r', StringComparison.Ordinal) ? line[..^1] : line;
        }
    }

    // Whether a line holds a marker of release-please.
    private static bool HoldsMarker(string line)
        => line.Contains(MarkerPrefix, StringComparison.Ordinal);

    // Whether a line opens a block of annotated lines: it holds a
    // start marker, which is `x-release-please-start-` followed by one
    // of the scopes release-please reads.
    private static bool HoldsStart(string line)
        => StartMarkerPattern.IsMatch(line);

    // Whether a line closes a block of annotated lines.
    private static bool HoldsEnd(string line)
        => line.Contains(EndMarker, StringComparison.Ordinal);

    private static string JoinPaths(string packagePath, string path)
        => packagePath is "." ? path : packagePath + "/" + path;

    private static string NormalizePath(string path, string what)
    {
        string normalized = path.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        normalized = normalized.TrimStart('/').TrimEnd('/');
        if (normalized.Length is 0)
        {
            throw new JsonException($"{what} must not be empty");
        }

        return normalized;
    }

    // The paths release-please owns: the whole files, the generic ones
    // and the patterns of the globs (case 0010 R-062, spec C-9).
    //
    // The record holds every path and every pattern in the order the
    // config names them in `Paths`, so a caller that wants only the
    // paths reads the lists by name.
    internal sealed record ReleasePleaseOwned(
        IReadOnlyList<string> WholeFiles,
        IReadOnlyList<string> GenericFiles,
        IReadOnlyList<string> WholeGlobs,
        IReadOnlyList<string> GenericGlobs,
        IReadOnlyList<string> Paths);

    // The paths a config names, split by how release-please owns them.
    private sealed class ConfigPaths
    {
        public List<string> Paths { get; } = [];

        public List<string> WholeFiles { get; } = [];

        public List<string> GenericFiles { get; } = [];

        public List<string> WholeGlobs { get; } = [];

        public List<string> GenericGlobs { get; } = [];
    }

    // An extra file of a config: its path (a pattern when the config
    // sets `glob`), whether the path is relative to the root of the
    // repository, and how release-please writes the file.
    private readonly record struct ExtraFile(string Path, bool RootRelative, bool Glob, bool Generic);

    // The changelog of a package: its path, and whether the path is
    // relative to the root of the repository.
    private readonly record struct ChangelogPath(string Path, bool RootRelative);

    // The manifest of the legislator: the files it owns and the version
    // of the legislator that wrote them. A version the manifest does not
    // name is no version.
    internal sealed record LegislatorManifest(IReadOnlyList<string> OwnedFiles, string? Version);

    private readonly record struct ParsedVersion(long Integer, Version? Dotted);
}
