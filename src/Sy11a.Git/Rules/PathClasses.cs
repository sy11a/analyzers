namespace Sy11a.Git.Rules;

// The class of a path: text, test, build or CI, neutral, or code (case
// 0010 R-050, R-051, R-053).
//
// The precedence is: text (the built-in globs and
// 'splitCodeAndText.text'), then test, then a shipped path under 'src/'
// is code, then build or CI, then neutral, and otherwise code.
internal static class PathClasses
{
    // The text paths (R-050): the documentation of the repository and its
    // licence.
    private static readonly string[] _textGlobs = ["**/*.md", "docs/**", "LICENSE*"];

    // The test paths (R-051): the tests of the repository.
    private static readonly string[] _testGlobs = ["**/*Tests*/**", "**/*.Tests.*", "**/tests/**", "**/test/**"];

    // The build and CI paths (R-053): the pipeline of the repository, the
    // configuration of the build and the files that ship with a package.
    private static readonly string[] _buildOrCiGlobs =
    [
        ".github/**",
        ".config/**",
        "**/*.props",
        "**/*.targets",
        "**/*.csproj",
        "**/*.sln",
        "**/*.slnx",
        "global.json",
        "nuget.config",
        "NuGet.Config",
        "NuGet.config",
        "**/buildTransitive/**",
        ".release-please/**",
        "release-please-config.json",
        ".release-please-manifest.json",
        ".gitignore",
        ".gitattributes",
        ".editorconfig",
        "tools/**",
        "scripts/**",
        "eng/**",
        "architecture.yaml",
    ];

    // The neutral paths (R-053): the agent configuration of the repository.
    // They drive neither a build-only nor a hidden-code advisory.
    private static readonly string[] _neutralGlobs = [".lean-worker/**", ".claude/**"];

    // The shipped paths under 'src/' (R-053): project, props and targets
    // files, and the build and buildTransitive files that travel with a
    // package, are code and not build paths.
    private static readonly string[] _shippedGlobs =
    [
        "**/*.csproj",
        "**/*.props",
        "**/*.targets",
        "**/build/**",
        "**/buildTransitive/**",
    ];

    // The prefix of the sources of the repository, where the shipped files
    // live (R-053).
    private const string SourcesPrefix = "src/";

    // Whether the path is a text path (R-050): the documentation, the
    // licence and the paths the settings file adds.
    //
    // The list of extra globs is required: a missing list throws.
    public static bool IsText(string path, IReadOnlyList<string> extraTextGlobs)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(extraTextGlobs);

        if (Matches(_textGlobs, path))
        {
            return true;
        }

        if (PathGlob.AnyMatch(extraTextGlobs, path))
        {
            return true;
        }

        return false;
    }

    // Whether the path is a test path (R-051).
    //
    // Text wins over test: the rules check text first, so a text path
    // such as 'tests/README.md' stays text.
    public static bool IsTest(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return Matches(_testGlobs, path);
    }

    // Whether the path is a build or CI path (R-053).
    //
    // Text wins over every other class, test wins over build or CI, and a
    // path under 'src/' that ships with the package is not a build path but
    // code (R-053).
    public static bool IsBuildOrCi(string path, IReadOnlyList<string> extraTextGlobs)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(extraTextGlobs);

        if (IsText(path, extraTextGlobs))
        {
            return false;
        }

        if (IsTest(path))
        {
            return false;
        }

        if (IsShipped(path))
        {
            return false;
        }

        return Matches(_buildOrCiGlobs, path);
    }

    // Whether the path is a build or CI path when there are no extra text
    // globs.
    public static bool IsBuildOrCi(string path)
        => IsBuildOrCi(path, Array.Empty<string>());

    // Whether the path is neutral (R-053): it is agent configuration that
    // is not text, test, build or CI.
    public static bool IsNeutral(string path, IReadOnlyList<string> extraTextGlobs)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(extraTextGlobs);

        return !IsText(path, extraTextGlobs)
            && !IsTest(path)
            && !IsBuildOrCi(path, extraTextGlobs)
            && Matches(_neutralGlobs, path);
    }

    // Whether the path is a code path: it is neither text, nor a test, nor
    // a build or CI path, nor neutral (R-050, R-051, R-053).
    public static bool IsCode(string path, IReadOnlyList<string> extraTextGlobs)
    {
        ArgumentNullException.ThrowIfNull(path);

        return !IsText(path, extraTextGlobs)
            && !IsTest(path)
            && !IsBuildOrCi(path, extraTextGlobs)
            && !IsNeutral(path, extraTextGlobs);
    }

    // Whether the path ships with the package: it lies under 'src/' and it
    // is a project file, a props file, a targets file, or a file under
    // 'build/' or 'buildTransitive/' that travels with a package (R-053).
    private static bool IsShipped(string path)
    {
        return path.StartsWith(SourcesPrefix, StringComparison.Ordinal)
            && Matches(_shippedGlobs, path);
    }

    // Whether one of the globs names the path.
    private static bool Matches(string[] globs, string path)
    {
        foreach (string glob in globs)
        {
            if (PathGlob.IsMatch(glob, path))
            {
                return true;
            }
        }

        return false;
    }
}
