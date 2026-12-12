namespace Sy11a.Gate;

// The optional lists of a check report, bundled in one record so a caller
// that writes `report with { ... }` couples with one type instead of one
// type per list (case 0003 R-050). UriBases are the extra SARIF base ids a
// finding can be relative to besides the repository (a host finding, relative
// to the dotnet root): id -> absolute directory path.
public sealed record CheckReportSections(
    IReadOnlyList<ReportSetting>? Settings,
    IReadOnlyList<NotCheckedRule>? NotChecked,
    IReadOnlyList<AdvisorySignal>? Advisory,
    IReadOnlyDictionary<string, string>? UriBases = null);
