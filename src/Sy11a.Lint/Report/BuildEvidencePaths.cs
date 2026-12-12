using System.Collections.Frozen;

namespace Sy11a.Lint.Report;

// The path helper for CompiledProject values populated from the MSBuild logger's
// BuildEvidence record (plan 0001 M7, T72). MSBuild's own recorded item paths come
// as %(Identity) or unevaluated project-relative spec; the old manifest produced
// %(FullPath) for everything (T73 deletes that manifest). This helper replays the
// %(FullPath) shape for the new record, with one entry point per kind of input:
//
//   - Normalize, for item specs (the Csc inputs, the editorconfig task's
//     FileName, the input-file hashes): a backslash is kept on Unix - it is an
//     ordinary name character there, not a separator, so folding it would make
//     the gate check a different file from the one the compiler opens (#841).
//     The trust checks refuse such a raw spelling
//     (PathHelper.TryFindUntrustedSpelling), and a source path holding one
//     fails the SARIF cross-check closed;
//   - NormalizeEvaluatedProperty, for evaluated property values the gate
//     builds paths from: an explicit allow-list of property names folds `\\`
//     on Unix like MSBuild does on use; every other property, and every trust
//     property, is kept raw (fail closed, #841 - see the method);
//   - NormalizeKeepingSegments, the always-keeping join: the same as Normalize
//     but with no lexical collapse - `.`/`..` segments survive in the raw
//     spelling (the raw join NormalizeTrustPath decides on, #867);
//   - NormalizeTrustPath, for the trust fields (the Analyzers and
//     AdditionalFiles item specs, MSBuildBinPath from which NetCoreRoot is
//     derived, and the raw-spelling side of the config table): the same join,
//     then the #867 agreement rule - a `..` is dangerous only when a link
//     comes before it, so every prefix before a `.`/`..` segment must be an
//     existing directory that resolves (PathHelper.ResolveFinal) to its
//     lexical full path; when every prefix
//     agrees the path collapses like Normalize, and any link or unresolvable
//     prefix keeps the raw spelling for the trust checks
//     (PathHelper.HasUntrustedSpelling) to refuse instead of judging the
//     collapsed result (#867). #923 decides who answers the agreement
//     question: the recorded build-time answer in gate mode, the lint-time
//     probe in msbuild mode (see the method);
//   - if the result is not rooted, it is combined with the project's evaluated
//     `MSBuildProjectDirectory`;
//   - then `Path.GetFullPath` is applied (Normalize, NormalizeEvaluatedProperty,
//     and NormalizeTrustPath's collapse branch) so the result has the OS-native
//     form (backslashes on Windows, forward slashes on Linux/macOS) and any `.`
//     or `..` segment is collapsed; a kept raw spelling (NormalizeKeepingSegments,
//     NormalizeTrustPath's keep branch) skips GetFullPath, so on Windows its
//     separators stay as recorded.
//
// The SARIF cross-check (EvidenceCrossCheck) compares two normalised paths with
// PathsEqual: both sides go through this helper so a SARIF `file:///path/to/foo.cs`
// matches a logger-side `/path/to/foo.cs` and not `.../path/to/foo.cs`-relative.
internal static class BuildEvidencePaths
{
    public static string Normalize(string value)
        => Normalize(value, projectDirectory: null);

    public static string Normalize(string value, string? projectDirectory)
        => NormalizeCore(value, projectDirectory, foldBackslashes: false, keepSegments: false);

    // The always-keeping join: no `\` fold, the same join to the project
    // directory, and the result is returned as spelled (no GetFullPath), so
    // `.`/`..` segments always survive. The trust fields do not use this form
    // directly - NormalizeTrustPath decides per path (#867); this is the raw
    // join that rule is built on.
    public static string NormalizeKeepingSegments(string value, string? projectDirectory)
        => NormalizeCore(value, projectDirectory, foldBackslashes: false, keepSegments: true);

    // #867: a `..` is dangerous only when a link comes before it. The joined,
    // uncollapsed spelling is collapsed only when, for EVERY `.`/`..` segment in
    // it, the prefix before that segment resolves to the same path both ways -
    // the kernel's walk (PathHelper.ResolveFinal) and the lexical full path
    // (PathHelper.NormalizeAbsolute) - so lexical and kernel resolution agree
    // and the collapse names the file the kernel opens. Any link before a
    // segment, or an unresolvable prefix, keeps the raw spelling so the trust
    // checks refuse it (PathHelper.HasUntrustedSpelling); a spelling with no
    // `.`/`..` segment has nothing to disagree about and collapses like
    // Normalize.
    //
    // #923 (ruling of spec 0001, session 2026-10-27): `prefixesAgree` owns the
    // agreement answer for the joined spelling it is given, and WHO answers it
    // is the mode decision of the caller. Gate mode (the evidence comes from
    // the live build's logger) passes the build-time answer the logger
    // recorded - never a disk probe here - so a link swapped between build and
    // lint cannot change the verdict; msbuild mode (evidence replayed from a
    // binlog after the build, no record) passes TrustPathPrefixes.Agree, the
    // documented lint-time probe residual. The collapse logic itself stays in
    // this one place.
    public static string NormalizeTrustPath(string value, string? projectDirectory, Func<string, bool> prefixesAgree)
    {
        string raw = NormalizeCore(value, projectDirectory, foldBackslashes: false, keepSegments: true);
        if (string.IsNullOrEmpty(raw))
        {
            return raw;
        }

        return prefixesAgree(raw) ? Path.GetFullPath(raw) : raw;
    }

    // These are the SDK output-path properties (and the two config paths built
    // from them) whose Linux defaults hold `\\` and which MSBuild folds on use;
    // any other property, and every trust property, is kept raw so a `\\`
    // spelling is refused (#841).
    private static readonly FrozenSet<string> _msbuildFoldedProperties =
        new[]
        {
            "BaseIntermediateOutputPath",
            "BaseOutputPath",
            "IntermediateOutputPath",
            "OutDir",
            "GeneratedMSBuildEditorConfigFile",
            "Sy11aGeneratedCodeConfigFile",
        }.ToFrozenSet(StringComparer.Ordinal);

    // Evaluated property values are folded like MSBuild folds them on use, but
    // only for the allow-listed property names above: the logger records the
    // raw value, and on Linux the SDK's own defaults hold backslashes
    // (`BaseIntermediateOutputPath` = `obj\`, `IntermediateOutputPath` =
    // `obj\Debug/net10.0/`, `OutDir` = `bin\Debug/net10.0/`) that MSBuild turns
    // into separators whenever it consumes the value. Without the fold the gate
    // would record `/repo/X/obj\Debug/...` while the compiler used
    // `/repo/X/obj/Debug/...`, and every generated-file match against the real
    // directory would miss (false SY-GENERATED / SY-TIERLIST findings). The
    // allow-list fails closed: every other property - and every trust property
    // (Sy11aAnalyzersPackageDir, NuGetPackageRoot, NetCoreRoot) - is kept raw,
    // so on Unix a `\` in its value is an ordinary name character and the trust
    // checks refuse the spelling (PathHelper.TryFindUntrustedSpelling, #841).
    // Item specs keep their backslashes (Normalize) for the same reason.
    public static string NormalizeEvaluatedProperty(string propertyName, string value, string? projectDirectory)
        => NormalizeCore(value, projectDirectory, foldBackslashes: _msbuildFoldedProperties.Contains(propertyName), keepSegments: false);

    private static string NormalizeCore(string value, string? projectDirectory, bool foldBackslashes, bool keepSegments)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        // MSBuild folds only the (relative) property value and joins it to the
        // raw project directory: folding the directory too would, for a project
        // directory that holds `\\` (an ordinary name character on Unix, #841),
        // name a different directory than the one MSBuild used.
        string candidate = value;
        string? directory = projectDirectory;

        if (foldBackslashes && !OperatingSystem.IsWindows())
        {
            candidate = candidate.Replace('\\', '/');
        }

        if (!Path.IsPathFullyQualified(candidate) && !string.IsNullOrEmpty(directory))
        {
            string combined = OperatingSystem.IsWindows()
                ? directory.TrimEnd('/', '\\') + "/" + candidate.TrimStart('/', '\\')
                : directory.TrimEnd('/') + "/" + candidate.TrimStart('/');
            candidate = combined;
        }

        if (keepSegments)
        {
            // #867: the keeping form returns the result as spelled.
            return candidate;
        }

        return Path.GetFullPath(candidate);
    }
}