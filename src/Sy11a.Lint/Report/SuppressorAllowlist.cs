using System.Text.RegularExpressions;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// Operator-approved. Each entry is a policy decision (decision 0005): the only
// DiagnosticSuppressors allowed to silence a gated rule are listed below. Each
// pair is bound to the assembly that must ship it: the Meziantou entries match
// the version pinned in Directory.Packages.props (3.0.340), xUnit matches
// exactly the xunit.analyzers versions pinned by operator decision 2026-10-11
// (PackageLocation.XunitAnalyzersVersions, the same pins as the PackageLocation
// analyzer shapes), and SYS0001/SYS0002/SYS0003/SYS0004/SYS0005/SYS0006 are the package's own
// suppressors. A repository's own analyzer could declare the same ID and pin
// a path into the run, so IsAllowed also verifies that the project loads no
// untrusted analyzer that could declare the same ID. In profile mode the Meziantou
// and own suppressors are trusted from the run's verified inject copy of their own
// package at the same pins (PackageLocation.TryGetInjectPackageAnalyzerSegments).
internal static partial class SuppressorAllowlist
{
    // Meziantou.Analyzer 3.0.340 (pinned in Directory.Packages.props). The band is the
    // package's per-language analysis DLL subfolder under analyzers/dotnet/ (e.g.
    // roslyn4.7, roslyn4.14); the same dll is published under multiple bands. The
    // band regex matches any roslynN.N, per M4 review 2 nit 3.
    // The package id and the version are the gate's own pins, held once in
    // PackageLocation (the place that owns the analyzer pins) and aliased here so
    // the allowlist reads in one vocabulary. The aliases are private: this file's
    // own use of the pins, each of which is spelled once in production.
    private const string MeziantouAnalyzerPackage = PackageLocation.MeziantouAnalyzerPackageId;
    private const string MeziantouAnalyzerVersion = PackageLocation.MeziantouAnalyzerVersion;
    private const string MeziantouAnalyzerDllName = "Meziantou.Analyzer.dll";

    private const string XunitAnalyzersPackage = "xunit.analyzers";

    private static readonly HashSet<string> _xunitAnalyzersDllNames =
        [
            with(StringComparer.OrdinalIgnoreCase),
            "xunit.analyzers.dll",
            "xunit.analyzers.fixes.dll",
        ];

    [GeneratedRegex(@"^roslyn\d+\.\d+$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex MeziantouBandRegex { get; }

    // Each allowlisted (suppressor id, rule) pair with the source it must come from; one id
    // may silence more than one rule (SYS0006: MA0053 and CA1852), each pair on its own row.
    // The one table the pair check, the trusted-source check, the path-shape check and the
    // refusal note (SuppressorDllNames) all read, so the ids are spelled once (#1051).
    private enum SuppressorSource
    {
        Own,
        Meziantou,
        Xunit,
    }

    // Each source's (id, rule) pairs, as rows of literals; the table below joins them.
    private static readonly (string Id, string Rule)[] _ownEntries =
    [
        ("SYS0001", "CA1515"),
        ("SYS0002", "MA0182"),
        ("SYS0003", "CA5391"),
        ("SYS0004", "CA1862"),
        ("SYS0005", "VSTHRD202"),
        ("SYS0006", "MA0053"),
        ("SYS0006", "CA1852"),
    ];

    private static readonly (string Id, string Rule)[] _xunitEntries =
    [
        ("xUnitSuppress-CA1515", "CA1515"),
    ];

    private static readonly (string Id, string Rule)[] _meziantouEntries =
    [
        ("MAS0001", "CA1822"),
        ("MAS0002", "CA1822"),
        ("MAS0003", "IDE0058"),
        ("MAS0004", "CA1507"),
    ];

    // Declared after the pairs it reads: static fields initialise in text order.
    private static readonly Dictionary<(string Id, string Rule), SuppressorSource> _entries = Entries(
        (SuppressorSource.Own, _ownEntries),
        (SuppressorSource.Xunit, _xunitEntries),
        (SuppressorSource.Meziantou, _meziantouEntries));

    // The reason an allowlisted DiagnosticSuppressor id is refused for this project.
    // Allowed: the (id, rule) pair is allowlisted, the project loads a trusted source
    // for it, and no untrusted analyzer is loaded next to it.
    // NotAllowlisted: the id is unknown or it is bound to a different rule.
    // EmptyAnalyzerList: the (id, rule) pair is allowlisted but the project records no
    // analyzers at all (record is incomplete).
    // SuppressorSourceNotTrusted: the pair is allowlisted but none of the project's
    // analyzers is the suppressor's own DLL.
    // ProjectLoadsUntrustedAnalyzer: the pair is allowlisted and a trusted source is
    // present, but the project also loads an analyzer that is not on the trusted list
    // and could declare the same id.
    // NoVerdict: the pair is allowlisted and a trusted source is present, but the
    // project also loads an analyzer whose package the gate could not verify (#1064):
    // the gate has no verdict about that analyzer, so the exemption is not granted.
    // The decision fails closed (the analyzer could declare the same id); the
    // rendering says the analyzer was not judged, and the run reports the SY-TRUST
    // problem that kept the verification from running.
    internal enum AllowlistResult
    {
        Allowed,
        NotAllowlisted,
        EmptyAnalyzerList,
        SuppressorSourceNotTrusted,
        ProjectLoadsUntrustedAnalyzer,
        NoVerdict,
    }

    public static bool IsAllowed(CheckState state, CompiledProject project, string suppressorId, string suppressedRuleId)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(project);

        return GetRefusalReason(state, project, suppressorId, suppressedRuleId, out _) is AllowlistResult.Allowed;
    }

    // The richer form: returns why a (id, rule) pair was refused, and the foreign
    // analyzer display text that caused a ProjectLoadsUntrustedAnalyzer refusal:
    // the signature branch renders "<path (package <id> <version>: <reason>)>", the
    // spelling branch "<path> (<reason>)"; the angle brackets are included either way.
    // Per M4 fix 21 item 2: the SY-SUPPRESS message names the refusal so a user reading the
    // output can tell whether the suppression was refused because the project's
    // suppressor's own DLL is not the trusted one, or because the project also
    // loads an analyzer that could declare the same id.
    internal static AllowlistResult GetRefusalReason(
        CheckState state, CompiledProject project, string suppressorId, string suppressedRuleId,
        out string? foreignAnalyzerPath)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(project);
        foreignAnalyzerPath = null;

        if (!_entries.TryGetValue((suppressorId, suppressedRuleId), out SuppressorSource source))
        {
            return AllowlistResult.NotAllowlisted;
        }

        // A suppression in the SARIF output proves some analyzer was loaded and
        // declared the ID; an empty analyzer list means the record is incomplete and
        // the pair cannot be verified as exempt.
        if (project.Analyzers.Count is 0)
        {
            return AllowlistResult.EmptyAnalyzerList;
        }

        // #1221: the entry's own source decides; no second lookup of the id.
        if (!ProjectLoadsTrustedSource(state, project, source))
        {
            return AllowlistResult.SuppressorSourceNotTrusted;
        }

        // #1064: an analyzer whose package the gate could not verify is not a
        // trusted one either: the decision keeps the refusal, and only the
        // rendering changes (the report says the analyzer was not judged).
        ForeignAnalyzer foreign = ProjectLoadsForeignAnalyzer(state, project, out foreignAnalyzerPath);
        if (foreign is ForeignAnalyzer.Untrusted)
        {
            return AllowlistResult.ProjectLoadsUntrustedAnalyzer;
        }

        if (foreign is ForeignAnalyzer.NoVerdict)
        {
            return AllowlistResult.NoVerdict;
        }

        return AllowlistResult.Allowed;
    }

    // The DLL file names the allowlist trusts as the source of a suppressor id, for the
    // refusal note only (#870): the same names the trusted-source check above matches.
    internal static IReadOnlyList<string> SuppressorDllNames(string suppressorId)
    {
        if (SourceOf(suppressorId) is not { } source)
        {
            return [];
        }

        return source switch
        {
            SuppressorSource.Own => [PackageLocation.OwnAnalyzer.Suppressor.DllName],
            SuppressorSource.Meziantou => [MeziantouAnalyzerDllName],
            SuppressorSource.Xunit => [.. _xunitAnalyzersDllNames.Order(StringComparer.Ordinal)],
            _ => [],
        };
    }

    private static bool ProjectLoadsTrustedSource(CheckState state, CompiledProject project, SuppressorSource source)
    {
        foreach (string analyzer in project.Analyzers)
        {
            // Per M4 fix 7 finding 2: reject a `.` or `..` segment, and on Unix
            // a `\`, on the raw recorded path, before any normalisation. The
            // path is the MSBuild-recorded %(FullPath) of an Analyzer item; a
            // real value has no such spelling, so one is consumer-controlled.
            if (PathHelper.HasUntrustedSpelling(analyzer))
            {
                continue;
            }

            string normalized = PathHelper.NormalizeAbsolute(analyzer);
            if (source is SuppressorSource.Own
                && PackageLocation.IsTrustedOwnAnalyzerPath(state.Trust, state.RepositoryRoot, state.SelfPolicy,
                    state.Tracked, project, normalized, PackageLocation.OwnAnalyzer.Suppressor, state.Inject))
            {
                return true;
            }

            // #1351: in profile mode the Meziantou suppressors load from the verified
            // inject copy, not the packages root, so IsAllowlistedAnalyzerPath (which
            // also needs valid trust roots) never sees them. Checked on its own path.
            if (source is SuppressorSource.Meziantou && IsInjectMeziantouSource(state, normalized))
            {
                return true;
            }

            if (IsAllowlistedAnalyzerPath(state.Trust, normalized, source))
            {
                return true;
            }
        }

        return false;
    }

    // Profile mode (0006 R-023, #1351): the Meziantou suppressor dll is trusted from the
    // inject copy <tempRoot>/policy/meziantou.analyzer/<pin>/ only when it is one of that
    // package's own verified analyzer dlls at the gate's pin (TryGetInjectPackageAnalyzerSegments)
    // and sits at the same exact place as in the packages root:
    // analyzers/dotnet/<band>/cs/Meziantou.Analyzer.dll (not the CodeFixers dll, not a
    // sub-folder). Neither the union of the verified analyzer paths nor the file name
    // alone makes a suppressor source.
    private static bool IsInjectMeziantouSource(CheckState state, string normalized)
    {
        return PackageLocation.TryGetInjectPackageAnalyzerSegments(state.RepositoryRoot, normalized, state.Inject,
                MeziantouAnalyzerPackage, MeziantouAnalyzerVersion, out string[]? belowPackage)
            && IsUnderMeziantouAnalyzerSegments([MeziantouAnalyzerPackage, MeziantouAnalyzerVersion, .. belowPackage]);
    }

    private static bool IsAllowlistedAnalyzerPath(TrustRoots trust, string normalized, SuppressorSource source)
    {
        if (!trust.Valid)
        {
            return false;
        }

        // Per M4 fix 7 finding 2: the caller's path was already checked for `.` /
        // `..` at the entry point. The double check here is defensive (a future
        // caller could pass a different path) and a no-op on the values that
        // reach this function today.
        if (PathHelper.HasUntrustedSpelling(normalized))
        {
            return false;
        }

        // Per M4 review 2 should-fix 3: resolve symlinks on the candidate path and on the
        // packages root before any trust match, and refuse any path that lands under the
        // repository root. A CI-prepared <id> -> $GITHUB_WORKSPACE/evil link would
        // otherwise pass this check.
        if (!TrustRoots.TryPlaceUnderPackagesRoot(normalized, trust.PackagesRoot, trust.RepositoryRoot,
            out string? resolved, out string? packagesRoot))
        {
            return false;
        }

        string relative = Path.GetRelativePath(packagesRoot, resolved);
        string[] segments = PathHelper.SplitSegments(relative);
        if (segments.Length is 0)
        {
            return false;
        }

        return source switch
        {
            SuppressorSource.Meziantou => IsUnderMeziantouAnalyzerSegments(segments),
            SuppressorSource.Xunit => IsUnderXunitAnalyzersSegments(segments),
            _ => false,
        };
    }

    private static bool IsUnderMeziantouAnalyzerSegments(string[] segments)
    {
        // Per M4 review 2 nit 3: the analyzers/dotnet/<band>/cs/<dll> segments are at a
        // fixed position (i == 2 for "analyzers") under the Meziantou package; the
        // previous "any depth" loop accepted side files and folder trees that the
        // per-suppressor allowlist never expected. Exact depth 7, with the band at index
        // 4 matching ^roslyn\d+\.\d+$.
        return segments.Length is 7
            && string.Equals(segments[0], MeziantouAnalyzerPackage, StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[1], MeziantouAnalyzerVersion, StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[2], "analyzers", StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[3], "dotnet", StringComparison.OrdinalIgnoreCase)
            && MeziantouBandRegex.IsMatch(segments[4])
            && string.Equals(segments[5], "cs", StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[6], MeziantouAnalyzerDllName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnderXunitAnalyzersSegments(string[] segments)
    {
        // Per M4 review 2 nit 3: xunit.analyzers DLLs sit at exact depth 6
        // (<id>/<v>/analyzers/dotnet/cs/<dll>). The previous "length >= 3" check trusted
        // any sub-file under the package folder; replace it with the exact layout so a
        // side file in a xunit.v3 shipper folder is not waved through. Per operator
        // decision 2026-10-11 the version segment must be one of the exact pins
        // (PackageLocation.XunitAnalyzersVersions, the same set as the
        // AnalyzerShape.PinnedDepth entries), not any plain NuGet version.
        return segments.Length is 6
            && string.Equals(segments[0], XunitAnalyzersPackage, StringComparison.OrdinalIgnoreCase)
            && PackageLocation.XunitAnalyzersVersions.Contains(segments[1])
            && string.Equals(segments[2], "analyzers", StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[3], "dotnet", StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[4], "cs", StringComparison.OrdinalIgnoreCase)
            && _xunitAnalyzersDllNames.Contains(segments[5]);
    }

    // What the walk over the project's analyzers found: no foreign analyzer at
    // all, one that no trust source vouches for, or one whose package the gate
    // could not verify (#1064 - the gate has no verdict about it, so it is
    // neither trusted nor refused on its own account).
    private enum ForeignAnalyzer
    {
        None,
        Untrusted,
        NoVerdict,
    }

    private static ForeignAnalyzer ProjectLoadsForeignAnalyzer(CheckState state, CompiledProject project,
        out string? foreignAnalyzerPath)
    {
        // #666: the refusal names every untrusted analyzer, not only the first. #1221: the
        // walk always finishes, and an untrusted analyzer wins over one without a verdict
        // wherever it stands in the list: the refusal names what the gate refused, and
        // "not judged" is the answer only when nothing was refused outright. Both kinds
        // refuse the exemption; only the rendering differs.
        SortedSet<string> untrusted = [with(StringComparer.Ordinal)];
        bool sawNoVerdict = false;
        foreach (string analyzer in project.Analyzers)
        {
            ForeignAnalyzer verdict = JudgeAnalyzer(state, project, analyzer, out string? display);
            if (verdict is ForeignAnalyzer.NoVerdict)
            {
                sawNoVerdict = true;
                continue;
            }

            if (verdict is ForeignAnalyzer.Untrusted)
            {
                _ = untrusted.Add(display ?? "<unnamed analyzer>");
            }
        }

        if (untrusted.Count > 0)
        {
            foreignAnalyzerPath = string.Join(", ", untrusted);
            return ForeignAnalyzer.Untrusted;
        }

        foreignAnalyzerPath = null;
        return sawNoVerdict ? ForeignAnalyzer.NoVerdict : ForeignAnalyzer.None;
    }

    // One analyzer of the project: None when a trust source vouches for it, else Untrusted
    // with its display text, or NoVerdict (#1064) when its package could not be verified.
    private static ForeignAnalyzer JudgeAnalyzer(CheckState state, CompiledProject project, string analyzer,
        out string? display)
    {
        display = null;
        PackageSignatureTrust.Cache? signatureTrust = state.SignatureTrust;

        // Per M4 fix 7 finding 2: a `.` or `..` segment on the raw path is a
        // foreign analyzer. The IsTrustedAnalyzerPath / IsTrustedOwnAnalyzerPath
        // checks already enforce the same rule, but the entry point check keeps
        // the intent obvious and avoids the normalisation below.
        if (PathHelper.TryFindUntrustedSpelling(analyzer, out UntrustedSpelling reason))
        {
            display = $"<{UntrustedSpellingNote.Neutralise(analyzer)}> ({PathHelper.DescribeUntrustedSpelling(reason)})";
            return ForeignAnalyzer.Untrusted;
        }

        string normalized = PathHelper.NormalizeAbsolute(analyzer);
        if (PackageLocation.IsTrustedAnalyzerPath(state.Trust, normalized, project, state.Inject)
            || PackageLocation.OwnAnalyzer.ByDllName.Values.Any(own =>
                PackageLocation.IsTrustedOwnAnalyzerPath(state.Trust, state.RepositoryRoot, state.SelfPolicy,
                    state.Tracked, project, normalized, own, state.Inject))
            || PackageLocation.IsTrustedYamlDotNetPath(state.Trust, state.RepositoryRoot, state.SelfPolicy,
                state.Tracked, project, normalized, state.Inject))
        {
            return ForeignAnalyzer.None;
        }

        // Per M4 fix 24, operator decision 2026-10-10 (B): a Microsoft author-signed
        // analyzer package is a trusted analyzer source for this rule only (it does
        // not become a suppressor source, a policy analyzer, or the policy
        // package). The verdicts were computed once per run by
        // PackageSignatureTrust.EvaluateAsync; the query is a dictionary lookup.
        // A verification that could not run (#1064): the gate has no verdict about
        // this analyzer; the exemption is not granted either way, only the rendering
        // changes (the report says the analyzer was not judged).
        if (signatureTrust is not null)
        {
            if (signatureTrust.HasNoVerdict(normalized))
            {
                return ForeignAnalyzer.NoVerdict;
            }

            if (signatureTrust.IsTrustedAnalyzer(normalized))
            {
                return ForeignAnalyzer.None;
            }

            display = "<" + UntrustedSpellingNote.Neutralise(signatureTrust.DescribeUntrusted(normalized,
                FormatForeignAnalyzerPath(normalized, state.Trust))) + ">";
            return ForeignAnalyzer.Untrusted;
        }

        display = "<" + UntrustedSpellingNote.Neutralise(FormatForeignAnalyzerPath(normalized, state.Trust)) + ">";
        return ForeignAnalyzer.Untrusted;
    }

    // Render the offending analyzer path as it should appear in the SY-SUPPRESS
    // message: relative to the packages root when the path lands under it, otherwise
    // the full resolved path. The packages root is taken from the trust decision,
    // never from a recorded value, so a build-file line that sets NuGetPackageRoot
    // cannot influence the displayed path. Per M4 review 10 finding 3: the resolved
    // analyzer path is compared against the resolved root (ResolveFinal no longer
    // carries a "//" seed), so the rendering matches the signature cache's renderer.
    private static string FormatForeignAnalyzerPath(string normalized, TrustRoots trust)
    {
        if (PathHelper.ResolveFinal(trust.PackagesRoot) is not { Length: > 0 } packagesRoot)
        {
            return normalized;
        }

        if (PathHelper.ResolveFinal(normalized) is not { } resolved)
        {
            return normalized;
        }

        return TrustRoots.RelativeToRoot(resolved, packagesRoot);
    }

    // One table over every source; an id listed twice fails the type initialiser.
    // The tuple key compares its strings with the default (ordinal) comparer.
    private static Dictionary<(string Id, string Rule), SuppressorSource> Entries(
        params (SuppressorSource Source, (string Id, string Rule)[] Pairs)[] groups)
    {
        Dictionary<(string Id, string Rule), SuppressorSource> entries = [];
        foreach ((SuppressorSource source, (string Id, string Rule)[] pairs) in groups)
        {
            foreach ((string id, string rule) in pairs)
            {
                entries.Add((id, rule), source);
            }
        }

        return entries;
    }

    // The source an allowlisted id must come from, whatever rule it silences; null for an
    // unknown id. Every pair of one id is listed under one source.
    private static SuppressorSource? SourceOf(string suppressorId)
    {
        foreach (KeyValuePair<(string Id, string Rule), SuppressorSource> entry in _entries)
        {
            if (string.Equals(entry.Key.Id, suppressorId, StringComparison.Ordinal))
            {
                return entry.Value;
            }
        }

        return null;
    }
}
