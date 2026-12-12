using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.TestGate;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TestProjectShapeAnalyzer : DiagnosticAnalyzer
{
    private const string HelpLink = "https://github.com/sy11a/sy11a_analyzers/blob/master/docs/cases/0002-test-gate/spec.md";

    // The policy floor for the xunit.v3 version (R-011). A constant on purpose: a consumer
    // must not be able to lower the policy through an MSBuild property.
    private const string VersionFloorText = "4.0.0";

    // The xunit.v3 version the gate supports at the next major (R-011): it is
    // above the floor, so a project on it passes the version check. The test
    // site asserts that, and a test that spells the version as a literal keeps
    // a copy of the pin (SYT0010), so the value lives here and the test takes
    // it from production. Internal: it is the hook of the test rows
    // (InternalsVisibleTo Sy11a.Analyzers.SmallTests), not a fact for a
    // consumer of the package.
    internal const string SupportedXunitMajorVersion = "5.0.0";

    private static readonly int[] _versionFloor = [4, 0, 0, 0];

    // The pinned coverlet.MTP version (R-064). A constant on purpose: a consumer must
    // not be able to lower the policy through an MSBuild property.
    private const string CoverletMtpPinnedVersion = "10.1.0";

    private static readonly DiagnosticDescriptor _notXunitV3Rule = new(
        id: "SYT0003",
        title: "Test project is not xUnit v3 on Microsoft.Testing.Platform",
        messageFormat: "Project '{0}' is not xUnit v3 on Microsoft.Testing.Platform: {1}. Fix: reference xunit.v3, set <OutputType>Exe</OutputType> and select the Microsoft.Testing.Platform runner in global.json, or reference the Sy11a.Analyzers package so its targets compute the shape facts (R-010, R-013).",
        category: "Sy11a.Tests",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The test gate (tiers, sandbox, mutation runs) is built for xUnit v3 on Microsoft.Testing.Platform; a project on another framework or runner is outside it.",
        helpLinkUri: HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor _versionRule = new(
        id: "SYT0004",
        title: "xunit.v3 version is below the policy floor or set inline",
        messageFormat: "Project '{0}': {1}. Fix: pin xunit.v3 in Directory.Packages.props with <PackageVersion Include=\"xunit.v3\" Version=\"" + VersionFloorText + "\" /> or higher, and reference it without a Version or VersionOverride (R-011).",
        category: "Sy11a.Tests",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "An old xunit.v3 lacks fixes the gate relies on, and a version set per project drifts from the rest of the repository.",
        helpLinkUri: HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor _targetFrameworkRule = new(
        id: "SYT0005",
        title: "Test project target framework differs from a referenced project",
        messageFormat: "Project '{0}' targets '{1}', but referenced project '{2}' targets '{3}'. Fix: set the test project's <TargetFramework> to the same value as the project under test (R-012).",
        category: "Sy11a.Tests",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Tests on another target framework run the production code on a runtime it never ships on.",
        helpLinkUri: HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor _mtpPropertyRule = new(
        id: "SYT0006",
        title: "Test project sets an MTP property that xUnit v3 already provides",
        messageFormat: "Project '{0}' declares MSBuild property '{1}', which xUnit v3 already provides (xunit lab #134). Fix: remove the property declaration from the project file (R-013).",
        category: "Sy11a.Tests",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "xunit.v3 already sets this for Microsoft.Testing.Platform (lab #134); the extra line changes nothing and hides what the project really configures.",
        helpLinkUri: HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor _coverletRule = new(
        id: "SYT0009",
        title: "Test project does not reference coverlet.MTP at the pinned version",
        messageFormat: "Project '{0}': {1}. Fix: reference coverlet.MTP in the project and pin it in Directory.Packages.props with <PackageVersion Include=\"coverlet.MTP\" Version=\"[" + CoverletMtpPinnedVersion + "]\" /> (R-064).",
        category: "Sy11a.Tests",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "sy11a-test reads changed-lines coverage from coverlet.MTP; a test project without it, or on another version, gives no or different coverage data.",
        helpLinkUri: HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(_notXunitV3Rule, _versionRule, _targetFrameworkRule, _mtpPropertyRule, _coverletRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationAction(static analysisContext => AnalyzeCompilation(analysisContext));
    }

    private static void AnalyzeCompilation(CompilationAnalysisContext context)
    {
        AnalyzerConfigOptions globalOptions = context.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
        bool isTestProject = IsFlagOn(globalOptions, "build_property.IsTestProject")
            || IsFlagOn(globalOptions, "build_property.IsTestingPlatformApplication");
        if (!isTestProject)
        {
            return;
        }

        // Fail closed (R-010 to R-013): without the marker the package target did not run
        // (the analyzers are used without the package's buildTransitive targets), so every
        // fact is missing and the remaining checks would only produce noise about empty
        // values. Report once, naming why the checks did not run, and stop.
        if (!IsFlagOn(globalOptions, "build_property.Sy11aShapeComputed"))
        {
            context.ReportDiagnostic(Diagnostic.Create(_notXunitV3Rule, Location.None,
                context.Compilation.Assembly.Name,
                "the shape facts were not computed: the Sy11a.Analyzers package target Sy11aComputeTestShape did not run, so the shape checks are skipped"));
            return;
        }

        bool hasXunit = IsFlagOn(globalOptions, "build_property.Sy11aShapeHasXunit3");
        bool onMtp = IsFlagOn(globalOptions, "build_property.IsTestingPlatformApplication");
        if (!hasXunit || !onMtp)
        {
            List<string> missing = [];
            if (!hasXunit)
            {
                missing.Add("no direct PackageReference to xunit.v3");
            }

            if (!onMtp)
            {
                missing.Add("IsTestingPlatformApplication is not true");
            }

            context.ReportDiagnostic(Diagnostic.Create(_notXunitV3Rule, Location.None,
                context.Compilation.Assembly.Name, string.Join("; ", missing)));
        }

        if (hasXunit)
        {
            ReportXunitVersion(context, globalOptions);
        }

        ReportTargetFrameworkMismatches(context, globalOptions);
        ReportMtpProperties(context, globalOptions);
        ReportCoverletMtp(context, globalOptions);
    }

    private static void ReportXunitVersion(CompilationAnalysisContext context, AnalyzerConfigOptions globalOptions)
    {
        _ = globalOptions.TryGetValue("build_property.Sy11aShapeXunit3Inline", out string? inline);
        _ = globalOptions.TryGetValue("build_property.Sy11aShapeXunit3Version", out string? declaredVersion);
        if (IsTrue(inline))
        {
            context.ReportDiagnostic(Diagnostic.Create(_versionRule, Location.None,
                context.Compilation.Assembly.Name,
                "the xunit.v3 version is set inline through Version or VersionOverride metadata"));
        }

        // The declared version is known whether or not it was set inline, so an
        // inline version that is also below the floor or unreadable gets both
        // diagnostics, not just the one about the inline declaration.
        string? versionProblem = GetVersionProblem(declaredVersion);
        if (versionProblem is null)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(_versionRule, Location.None,
            context.Compilation.Assembly.Name, versionProblem));
    }

    private static void ReportTargetFrameworkMismatches(CompilationAnalysisContext context, AnalyzerConfigOptions globalOptions)
    {
        _ = globalOptions.TryGetValue("build_property.Sy11aShapeTargetFrameworks", out string? ownRaw);
        List<string> own = SplitList(ownRaw, ',');
        if (own.Count is 0)
        {
            return;
        }

        _ = globalOptions.TryGetValue("build_property.Sy11aShapeReferenceTargetFrameworks", out string? referencesRaw);
        foreach (string entry in SplitList(referencesRaw, '|'))
        {
            int separator = entry.IndexOf('=');
            if (separator < 0)
            {
                continue;
            }

            string name = entry.Substring(0, separator);
            List<string> referenced = SplitList(entry.Substring(separator + 1), ',');

            // netstandard-only projects are out of the comparison (R-012): a library
            // without a runtime of its own, and analyzers must be netstandard2.0. An
            // empty set is not skipped; it falls through to the mismatch below and is
            // reported (fail closed).
            if (referenced.Count > 0 && referenced.TrueForAll(static targetFramework => targetFramework.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (SameTargetFrameworks(own, referenced))
            {
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(_targetFrameworkRule, Location.None,
                context.Compilation.Assembly.Name, string.Join(", ", own), name, string.Join(", ", referenced)));
        }
    }

    private static void ReportMtpProperties(CompilationAnalysisContext context, AnalyzerConfigOptions globalOptions)
    {
        _ = globalOptions.TryGetValue("build_property.Sy11aShapeMtpProperties", out string? raw);
        List<string> reported = [];
        foreach (string name in SplitList(raw, ','))
        {
            if (reported.Contains(name))
            {
                continue;
            }

            reported.Add(name);
            context.ReportDiagnostic(Diagnostic.Create(_mtpPropertyRule, Location.None,
                context.Compilation.Assembly.Name, name));
        }
    }

    // R-064: the direct coverlet.MTP reference, at the pinned version and without an
    // inline version. A NuGet id is case-insensitive, but MSBuild has already compared
    // the identity that way in Sy11aComputeTestShape, so the fact here is final. Only
    // the exact pin counts: 10.1.0 and [10.1.0] pass, a floating version, a range, an
    // empty value and any other version are reported (fail closed).
    private static void ReportCoverletMtp(CompilationAnalysisContext context, AnalyzerConfigOptions globalOptions)
    {
        _ = globalOptions.TryGetValue("build_property.Sy11aShapeHasCoverletMtp", out string? hasCoverlet);
        if (!IsTrue(hasCoverlet))
        {
            context.ReportDiagnostic(Diagnostic.Create(_coverletRule, Location.None,
                context.Compilation.Assembly.Name,
                "references no coverlet.MTP"));
            return;
        }

        _ = globalOptions.TryGetValue("build_property.Sy11aShapeCoverletMtpInline", out string? inline);
        _ = globalOptions.TryGetValue("build_property.Sy11aShapeCoverletMtpVersion", out string? declaredVersion);
        if (IsTrue(inline))
        {
            context.ReportDiagnostic(Diagnostic.Create(_coverletRule, Location.None,
                context.Compilation.Assembly.Name,
                "sets the coverlet.MTP version inline"));
        }

        // Like SYT0004, the declared version is known whether or not it was set
        // inline, so an inline version that is also not the pin gets both
        // diagnostics, not just the one about the inline declaration.
        string text = (declaredVersion ?? string.Empty).Trim();
        if (string.Equals(text, CoverletMtpPinnedVersion, StringComparison.Ordinal)
            || string.Equals(text, $"[{CoverletMtpPinnedVersion}]", StringComparison.Ordinal))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(_coverletRule, Location.None,
            context.Compilation.Assembly.Name,
            $"coverlet.MTP is '{text}', the policy pins [{CoverletMtpPinnedVersion}]"));
    }

    // Returns null when the declared version is a readable NuGet version at or above the
    // floor; otherwise the SYT0004 reason. A range takes its lower bound ([4.0.1],
    // [4.0.1,5.0)); a prerelease counts below the release it belongs to (4.0.0-pre <
    // 4.0.0); empty, floating (*) and unparseable text is unreadable and reported (fail
    // closed).
    private static string? GetVersionProblem(string? declared)
    {
        string text = (declared ?? string.Empty).Trim();
        if (text.Length is 0)
        {
            return "the xunit.v3 version could not be read (the reference declares no version)";
        }

        string original = text;
        if (text[0] is '[' or '(' or ']')
        {
            int closing = text.LastIndexOfAny(['[', ']', '(', ')']);
            if (closing < 1)
            {
                return Unreadable(original);
            }

            text = text.Substring(1, closing - 1).Trim();
            int comma = text.IndexOf(',');
            if (comma >= 0)
            {
                text = text.Substring(0, comma).Trim();
            }
        }

        if (text.Contains("*", StringComparison.Ordinal))
        {
            return Unreadable(original);
        }

        if (!TryParseVersion(text, out (int Major, int Minor, int Patch, int Revision) number, out string? prerelease))
        {
            return Unreadable(original);
        }

        // A prerelease counts below the release it belongs to, so a prerelease whose
        // numeric part equals the floor (4.0.0-pre against the floor 4.0.0) is below
        // the floor too and must be reported.
        int order = CompareToFloor(number);
        if (order > 0 || (order is 0 && prerelease is null))
        {
            return null;
        }

        return prerelease is null
            ? $"the xunit.v3 version '{text}' is below the policy floor {VersionFloorText}"
            : $"the xunit.v3 version '{text}' is a prerelease below the policy floor {VersionFloorText}";
    }

    private static string Unreadable(string text) =>
        $"the xunit.v3 version '{text}' could not be read as a version";

    // major[.minor[.patch[.revision]]][-prerelease][+metadata], under NuGet's rules: no
    // signs, no empty parts, no leading zeros (except "0" itself), at most four numeric
    // parts, prerelease identifiers of [0-9A-Za-z-]. Build metadata is ignored.
    private static bool TryParseVersion(string text, out (int Major, int Minor, int Patch, int Revision) number, out string? prerelease)
    {
        number = (0, 0, 0, 0);
        prerelease = null;

        int plus = text.IndexOf('+');
        if (plus >= 0)
        {
            text = text.Substring(0, plus);
        }

        int dash = text.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = text.Substring(dash + 1);
            if (!IsPrereleaseValid(prerelease))
            {
                return false;
            }

            text = text.Substring(0, dash);
        }

        string[] parts = text.Split('.');
        if (parts.Length is 0 or > 4)
        {
            return false;
        }

        int[] values = new int[4];
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            if (part.Length is 0
                || (part.Length > 1 && part[0] is '0')
                || !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            {
                return false;
            }

            values[i] = value;
        }

        number = (values[0], values[1], values[2], values[3]);
        return true;
    }

    private static bool IsPrereleaseValid(string prerelease)
    {
        foreach (string identifier in prerelease.Split('.'))
        {
            if (identifier.Length is 0)
            {
                return false;
            }

            bool numeric = true;
            foreach (char character in identifier)
            {
                if (character is >= '0' and <= '9')
                {
                    continue;
                }

                numeric = false;
                if (character is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '-'))
                {
                    return false;
                }
            }

            if (numeric && identifier.Length > 1 && identifier[0] is '0')
            {
                return false;
            }
        }

        return true;
    }

    private static int CompareToFloor((int Major, int Minor, int Patch, int Revision) number)
    {
        int[] values = [number.Major, number.Minor, number.Patch, number.Revision];
        for (int i = 0; i < _versionFloor.Length; i++)
        {
            int order = values[i].CompareTo(_versionFloor[i]);
            if (order is not 0)
            {
                return order;
            }
        }

        return 0;
    }

    // Set equality: distinct entries, case-insensitive, order ignored. A duplicated
    // TFM on either side must not make two equal sets read as different.
    private static bool SameTargetFrameworks(List<string> own, List<string> referenced)
    {
        HashSet<string> ownSet = new(own, StringComparer.OrdinalIgnoreCase);
        HashSet<string> referencedSet = new(referenced, StringComparer.OrdinalIgnoreCase);
        return ownSet.SetEquals(referencedSet);
    }

    private static bool IsFlagOn(AnalyzerConfigOptions options, string key) =>
        options.TryGetValue(key, out string? value) && IsTrue(value);

    private static bool IsTrue(string? value) =>
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    // The encoding from Sy11aComputeTestShape: items separated by one character, trimmed,
    // with the empty pieces the editorconfig can produce dropped. '#' and ';' never
    // survive into a value (the editorconfig parser cuts them off), so the separators the
    // target chose are the only ones left.
    private static List<string> SplitList(string? raw, char separator)
    {
        List<string> values = [];
        if (raw is null)
        {
            return values;
        }

        foreach (string piece in raw.Split(separator))
        {
            string trimmed = piece.Trim();
            if (trimmed.Length > 0)
            {
                values.Add(trimmed);
            }
        }

        return values;
    }
}
