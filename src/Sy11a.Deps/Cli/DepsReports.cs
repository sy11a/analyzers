using Sy11a.Deps.Inputs;
using Sy11a.Deps.Rules;
using Sy11a.Gate;

namespace Sy11a.Deps.Cli;

// The reports this slice writes (case 0011 R-002): the clean one of a
// run that ended with nothing to report, the error report of a gate
// error, and the host report of the platform comparison. All go out
// through the same writer, so a gate error reads like a clean run, only
// failed. The error report carries the settings of the refused run as
// the clean one does — the deviations the run was refused under, when
// the run knew them (issue #968): a reader sees that the refusal
// happened under non-default settings. A refusal before the settings
// were read carries none, and the section is absent then.
internal static class DepsReports
{
    public static CheckReport Clean()
    {
        return new CheckReport(
            CheckStatus.Clean,
            CheckExitCodes.For(CheckStatus.Clean),
            DepsRuleTable.All,
            Array.Empty<Finding>(),
            Array.Empty<ToolProblem>(),
            Array.Empty<string>(),
            Run: null,
            Sections: new CheckReportSections(Settings: null, NotChecked: [], Advisory: []));
    }

    // The error report of a gate error: the problems, and the settings
    // the run was refused under — the deviations of the 'deps' section,
    // the same ones the clean report of the same run shows. Null when
    // the run knew no settings (a refusal before the settings file was
    // read): the section is absent then, exactly as before.
    public static CheckReport Error(IReadOnlyList<ToolProblem> problems, IReadOnlyList<ReportSetting>? settings = null)
    {
        return new CheckReport(
            CheckStatus.Error,
            CheckExitCodes.For(CheckStatus.Error),
            Array.Empty<RuleInfo>(),
            Array.Empty<Finding>(),
            problems,
            Array.Empty<string>(),
            Run: null,
            Sections: new CheckReportSections(Settings: settings, NotChecked: [], Advisory: []));
    }

    // The error report most gate errors are: one problem, no list to build.
    public static CheckReport Error(ToolProblem problem, IReadOnlyList<ReportSetting>? settings = null) => Error([problem], settings);

    // The host report (case 0011 R-060, R-004): the verdict's error
    // findings gate — any one of them is the findings status and its
    // exit, none is clean, the statuses `check` reads in Gate — while
    // the advisory signals and the not-checked lines only list. The
    // sections carry the dotnet root base a host finding's path is
    // relative to.
    public static CheckReport Host(HostVerdict verdict, PlatformListing platform)
    {
        HostReportParts parts = HostPlatform.Report(verdict, platform);
        return Of(parts.Findings, parts.Advisory, parts.NotChecked, settings: null, Bases(platform));
    }

    // The `check` report (case 0011 R-061, R-004): the host comparison
    // and the target frameworks of the head in one — the host findings
    // (DOTNET_ROOT based) and the SYV0022 findings (repository
    // relative, the writer's SRCROOT base), one rule table over every
    // fired rule, and the advisory signals and not-checked lines of
    // both. The settings header carries the deviations of the 'deps'
    // section (`CheckReportSections.Settings`, as Git's report does),
    // so a repository that excludes its own fixtures shows it in every
    // report, findings or clean. The status decides exactly as the
    // host report's does: any error finding is the findings status and
    // its exit, none is clean.
    public static CheckReport Check(
        HostVerdict verdict,
        PlatformListing platform,
        TfmVerdict frameworks,
        IReadOnlyList<string> excluded,
        bool excludedWithheld,
        IReadOnlyList<string> submodules,
        IReadOnlyList<ReportSetting> settings)
    {
        HostReportParts parts = HostPlatform.Report(verdict, platform);
        return Of(
            [.. parts.Findings, .. TfmPlatform.FindingsOf(frameworks)],
            [.. parts.Advisory, .. TfmPlatform.SignalsOf(frameworks)],
            [.. parts.NotChecked, .. TfmPlatform.NotCheckedOf(frameworks, excluded, excludedWithheld, submodules)],
            settings,
            Bases(platform));
    }

    // The one report every verdict-bearing run writes (R-004): the
    // findings that gate, the signals and lines that only list, the
    // rule table of the rules that fired, and the settings the
    // repository moved away from their defaults (null when the run
    // read no settings of its own, as `host` does).
    private static CheckReport Of(
        IReadOnlyList<Finding> findings,
        IReadOnlyList<AdvisorySignal> advisory,
        IReadOnlyList<NotCheckedRule> notChecked,
        IReadOnlyList<ReportSetting>? settings,
        IReadOnlyDictionary<string, string> bases)
    {
        CheckStatus status = findings.Count > 0 ? CheckStatus.Findings : CheckStatus.Clean;
        return new CheckReport(
            status,
            CheckExitCodes.For(status),
            DepsRuleTable.For(findings),
            findings,
            Array.Empty<ToolProblem>(),
            Array.Empty<string>(),
            Run: null,
            Sections: new CheckReportSections(Settings: settings, NotChecked: notChecked, Advisory: advisory, UriBases: bases));
    }

    // The one base a host finding's path is relative to; a project
    // finding needs no entry of its own — the SARIF writer declares
    // SRCROOT from the repository root it is given.
    private static IReadOnlyDictionary<string, string> Bases(PlatformListing platform)
        => new Dictionary<string, string>(StringComparer.Ordinal) { [HostPlatform.RootBaseId] = platform.Root };
}
