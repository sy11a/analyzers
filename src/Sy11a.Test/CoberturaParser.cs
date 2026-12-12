using System.Globalization;
using System.Xml.Linq;
using Sy11a.Gate;

namespace Sy11a.Test;

// Parses one Cobertura report (coverlet.MTP) into a FileCoverage. Lines come
// from class/lines/line, never from methods, which repeat them. Branches come
// from the same `line` element when its `branch` attribute is "True": the
// (c/t) of its `condition-coverage` attribute (R-082), parsed with the
// invariant culture; a malformed, zero-total, or out-of-range (c/t) is
// dropped. Malformed XML throws XmlException: the caller decides what to do.
// A file can be listed in several <class> elements (partial classes, nested
// and compiler-generated classes); its lines and branches merge, keeping the
// larger hit count. Hit counts above int.MaxValue are clamped (Cobertura's
// type is unsigned, .NET's hits is int).
internal static class CoberturaParser
{
    public static FileCoverage Parse(string xml, string repositoryRoot, Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(fileExists);

        XDocument document = XDocument.Parse(xml);
        XElement? root = document.Root;
        if (root is null)
        {
            return new FileCoverage(
                new Dictionary<string, Dictionary<int, int>>(StringComparer.Ordinal),
                new Dictionary<string, Dictionary<int, BranchCount>>(StringComparer.Ordinal));
        }

        List<string> sources = [.. root.Element("sources")?.Elements("source").Select(static source => source.Value) ?? []];
        Dictionary<string, Dictionary<int, int>> files = [with(StringComparer.Ordinal)];
        Dictionary<string, Dictionary<int, BranchCount>> branches = [with(StringComparer.Ordinal)];
        foreach (XElement classElement in root.Descendants("class"))
        {
            string? filename = classElement.Attribute("filename")?.Value;
            if (string.IsNullOrEmpty(filename))
            {
                continue;
            }

            string? path = ResolvePath(filename, sources, repositoryRoot, fileExists);
            if (path is null)
            {
                continue;
            }

            if (!files.TryGetValue(path, out Dictionary<int, int>? lines))
            {
                lines = [];
                files[path] = lines;
            }

            if (!branches.TryGetValue(path, out Dictionary<int, BranchCount>? branchLines))
            {
                branchLines = [];
                branches[path] = branchLines;
            }

            MergeLines(classElement, lines, branchLines);
        }

        return new FileCoverage(files, branches);
    }

    // A fully qualified filename is used as it is. Otherwise every <source>
    // in order gives a candidate: with a single source its candidate is
    // taken without asking, with several the first that exists wins, and
    // none existing drops the file (a class cannot live under two sources).
    // Only paths under the repository are kept, as repository-relative
    // paths; package assemblies built deterministically resolve outside the
    // repository and drop out too.
    private static string? ResolvePath(
        string filename,
        List<string> sources,
        string repositoryRoot,
        Func<string, bool> fileExists)
    {
        string candidate = filename;
        if (!Path.IsPathFullyQualified(candidate) && sources.Count > 0)
        {
            foreach (string source in sources)
            {
                string probe = Path.GetFullPath(Path.Combine(source, filename));
                if (sources.Count is 1 || fileExists(probe))
                {
                    candidate = probe;
                    break;
                }
            }
        }

        return Path.IsPathFullyQualified(candidate) && PathHelper.IsUnder(candidate, repositoryRoot)
            ? PathHelper.ToRepoRelative(candidate, repositoryRoot)
            : null;
    }

    private static void MergeLines(XElement classElement, Dictionary<int, int> lines, Dictionary<int, BranchCount> branches)
    {
        foreach (XElement line in classElement.Element("lines")?.Elements("line") ?? [])
        {
            string? number = line.Attribute("number")?.Value;
            string? hits = line.Attribute("hits")?.Value;
            if (number is null
                || !int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lineNumber))
            {
                continue;
            }

            int hitCount = ParseHitCount(hits);
            _ = lines.TryGetValue(lineNumber, out int known);
            lines[lineNumber] = Math.Max(known, hitCount);

            string? branch = line.Attribute("branch")?.Value;
            if (string.Equals(branch, "True", StringComparison.OrdinalIgnoreCase))
            {
                BranchCount? parsed = ParseBranchCount(line);
                if (parsed is { } branchCount)
                {
                    BranchCount effective = branchCount;
                    if (branches.TryGetValue(lineNumber, out BranchCount? existing))
                    {
                        effective = new BranchCount(
                            Math.Max(existing.Covered, branchCount.Covered),
                            Math.Max(existing.Total, branchCount.Total));
                    }

                    branches[lineNumber] = effective;
                }
            }
        }
    }

    // Cobertura's `condition-coverage` carries `number% (c/t)`; the (c/t) pair
    // is the only thing the rule needs. A zero-total or out-of-range pair means
    // a malformed line: drop it, the same way the spec handles unmeasured files
    // (R-080 already reports an unmeasured file, no finding from R-082).
    private static BranchCount? ParseBranchCount(XElement line)
    {
        string? conditionCoverage = line.Attribute("condition-coverage")?.Value;
        if (string.IsNullOrEmpty(conditionCoverage))
        {
            return null;
        }

        int openParen = conditionCoverage.IndexOf('(', StringComparison.Ordinal);
        int slash = conditionCoverage.IndexOf('/', openParen + 1, StringComparison.Ordinal);
        int closeParen = conditionCoverage.IndexOf(')', slash + 1, StringComparison.Ordinal);
        if (openParen < 0 || slash < 0 || closeParen < 0)
        {
            return null;
        }

        string coveredPart = conditionCoverage[(openParen + 1)..slash];
        string totalPart = conditionCoverage[(slash + 1)..closeParen];
        if (!int.TryParse(coveredPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int covered)
            || !int.TryParse(totalPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int total))
        {
            return null;
        }

        if (total <= 0 || covered < 0 || covered > total)
        {
            return null;
        }

        return new BranchCount(covered, total);
    }

    // Cobertura's `hits` is unsigned in spec, but a count above int.MaxValue
    // would silently become 0 under int.TryParse and read as uncovered. Parse
    // as long, clamp at int.MaxValue; a non-numeric or negative value is 0.
    private static int ParseHitCount(string? value)
    {
        if (value is null)
        {
            return 0;
        }

        if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            return 0;
        }

        if (parsed <= 0)
        {
            return 0;
        }

        if (parsed > int.MaxValue)
        {
            return int.MaxValue;
        }

        return (int)parsed;
    }
}
