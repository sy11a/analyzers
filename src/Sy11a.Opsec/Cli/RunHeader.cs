using System.Globalization;
using System.Text;
using Sy11a.Gate;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.Cli;

// The run's header block (case 0013 R-013, R-032): the facts of the scan the report states - the
// mode, how many files were scanned, how many were binary, how many gitlinks were skipped,
// how many symbolic links had their targets scanned, and that the protected list was seen -
// and, when the settings gave allowPaths entries, every entry (glob, rules, reason) with the
// scanned paths it exempted, or the word that it exempted nothing. The list's path and
// content are never printed; a path of the report that held a fragment was masked before
// anything else saw it.
//
// The block takes its facts as one record (RunFacts), so the slices that follow - the shape
// counts of R-023 - grow the record and append their own lines here, and no caller changes
// shape.
internal static class RunHeader
{
    public static string Render(RunFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        StringBuilder sb = new();
        Line(sb, "mode", facts.Mode);
        Line(sb, "scanned", string.Create(CultureInfo.InvariantCulture, $"{facts.Scanned} file{(facts.Scanned is 1 ? string.Empty : "s")}"));
        // The binary count is the shape rules' skip (R-023): SYO0001 still scans the raw
        // bytes of every binary blob, so the count names what the shapes did not see.
        Line(sb, "binary (shapes not scanned)", string.Create(CultureInfo.InvariantCulture, $"{facts.Binary}"));
        Line(sb, "gitlinks", string.Create(CultureInfo.InvariantCulture, $"{facts.Gitlinks}"));
        Line(sb, "list", "set");
        if (facts.Symlinks > 0)
        {
            // A symbolic link's blob is its target path, and that text is tracked content:
            // the scan reads it through the batch and scans it like a one-line text file
            // (R-004) - the link itself is never followed on disk, and its own path is
            // scanned like every other.
            Line(sb, "symlinks", string.Create(CultureInfo.InvariantCulture, $"{facts.Symlinks} (targets scanned)"));
        }

        AppendAllowPaths(sb, facts.AllowPaths);

        return sb.ToString();
    }

    // The allowPaths listing of the header (R-032): every entry the settings gave, with the
    // scanned paths it exempted under it, or the word that it exempted nothing. The glob and
    // the reason are content of the settings file the gate scans like any other blob, so they
    // are masked and shown the way every repository text is; the exempted paths are masked
    // like every other path of the report.
    private static void AppendAllowPaths(StringBuilder sb, IReadOnlyList<PathExemptions.Entry> entries)
    {
        if (entries.Count is 0)
        {
            return;
        }

        _ = sb.AppendLine("allowPaths:");
        foreach (PathExemptions.Entry entry in entries)
        {
            _ = sb.Append("- ");
            _ = sb.Append(ShownText.CodeSpan(ProtectedText.Mask(entry.Path)));
            _ = sb.Append(" (");
            _ = sb.AppendJoin(", ", entry.Rules);
            _ = sb.Append("): ");
            _ = sb.AppendLine(ShownText.Markdown(ProtectedText.Mask(entry.Reason)));
            if (entry.Exempted.Count is 0)
            {
                _ = sb.AppendLine("    exempts nothing");
                continue;
            }

            _ = sb.Append("    exempts ");
            _ = sb.AppendJoin(", ", entry.Exempted.Select(path => ShownText.CodeSpan(ProtectedText.Mask(path))));
            _ = sb.AppendLine();
        }
    }

    // One header line: the name and the value, both the gate's own words - nothing of the
    // repository, so nothing to escape.
    private static void Line(StringBuilder sb, string name, string value)
        => _ = sb.Append(name).Append(": ").AppendLine(value);
}
