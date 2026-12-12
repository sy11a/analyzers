using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Sy11a.Lint.Report;

// Per M4 fix 10 finding 4 + M4 fix 12 findings 2 and 3: the line-regex scanners for
// Include/Update, Sdk, globalPackagesFolder, and TreatAsLocalProperty miss entity-encoded
// values, odd quoting, and multi-line elements. Every build file (csproj, props,
// targets) and nuget.config is parsed with XDocument + LoadOptions.SetLineInfo so
// attribute and element values are decoded once, names compare case-insensitively as
// MSBuild and NuGet do, and finding locations come from IXmlLineInfo. A file that does
// not parse is SY-BUILDPROP at line 1 ("not well-formed; the gate cannot check it").
// The existing line-based scanners for NoWarn etc. stay in BuildFileScanner; this
// class covers only the token list the brief named.
//
// MSBuild property/item/metadata names are case-insensitive, so every name comparison
// here uses OrdinalIgnoreCase (sets: StringComparer.OrdinalIgnoreCase). Paths, rule
// IDs, and file contents stay case-sensitive.
//
// M4 fix 12 finding 2: TreatAsLocalProperty is read as an attribute on the root
// <Project>, not as an element. MSBuild sets it via <Project TreatAsLocalProperty="X;Y">;
// reading it from the project root matches what MSBuild actually does.
//
// M4 fix 12 finding 3: Include/Update may be multi-value ("A;B;C"). Split on ';', trim
// each, and check each item. The scanner cannot evaluate $(/@(/%( expressions, so an
// Include/Update on PackageReference / PackageVersion / GlobalPackageReference (or a
// Sdk / Project attribute on Import / Sdk / Project) that contains one of those
// markers is SY-BUILDPROP at that line; the standard $(MSBuildThisFileDirectory)-
// relative Import Project paths with no Sdk attribute are exempt (file imports by path
// are normal, Sdk-style ones are not).
internal static partial class BuildFileXmlScanner
{
    internal const string BuildPropRuleId = "SY-BUILDPROP";

    private const string MicrosoftNetSdk = "Microsoft.NET.Sdk";
    private const string SdkFamilyPrefix = "Microsoft.NET.Sdk.";
    // Per M4 review 4 finding 10: any compiler-package id that swaps the SDK's
    // toolset for an external one is SY-BUILDPROP. Microsoft.Net.Compilers is the
    // Roslyn-only package; Toolset.Framework is its framework redistributable;
    // Microsoft.NETCore.Compilers is the legacy .NET Core compiler package that
    // still ships in some projects. Each is matched case-insensitively against
    // Include / Update on a PackageReference / PackageVersion / GlobalPackageReference.
    private static readonly IReadOnlySet<string> _disallowedCompilerPackageIds =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Microsoft.Net.Compilers.Toolset",
            "Microsoft.Net.Compilers.Toolset.Framework",
            "Microsoft.Net.Compilers",
            "Microsoft.NETCore.Compilers",
        };
    private const string CannotEvaluateMessage = "the gate cannot evaluate this expression";

    // The known package sources are in TrustedSources (shared with InjectPackages,
    // the profile-mode trusted-source restore).
    private const string NoClearMessage = "packageSources has no <clear />; user and machine sources would be merged in";
    private const string CasingMessageTail = "NuGet section names are case-sensitive";

    // Per M4 review 4 finding 1: every gate token (any "Sy11aLint*" identifier
    // with optional leading underscore, the literal "sy11a-lint") is matched as
    // a whole identifier at a word boundary in element names, attribute values
    // and text nodes. The left boundary has to be enforced in code (see
    // GateTokenHits) because NonBacktracking has no lookbehind support; the
    // candidate regex itself has no lookbehind, so a hit must not sit inside
    // another identifier (e.g. "x_sy11alint" must not be accepted as a hit).
    // MSBuild property names are case-insensitive, so the regex uses IgnoreCase;
    // the literal list of names from DisallowedRepoBuildProperties and
    // ProjectPropertyNames.Expected is matched with the same comparer in
    // EmitGateTokenFinding. Per case 0006 step 2 point 7, the inject tokens
    // ("Sy11aInject*" / "sy11a.inject") are matched the same way.
    [GeneratedRegex(@"(?:_?Sy11a(?:Lint|Inject)[A-Za-z0-9_]*|sy11a-lint|sy11a\.inject)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex GateTokenCandidateRegex { get; }

    // The set of gate tokens to look for as whole identifiers inside attribute
    // values and text nodes. Built once from DisallowedRepoBuildProperties only,
    // per M4 review 5 finding 1: ProjectPropertyNames.Expected are package-self
    // and ordinary consumer properties; their mere presence in a build file is
    // not the same signal as "the consumer is recording a gate value". They are
    // used in the narrower TreatAsLocalProperty gate-set instead.
    private static readonly IReadOnlySet<string> _gatePropertyNames =
        BuildFileScanner.DisallowedRepoBuildProperties;

    // The set of names IsGatePropertyName should accept on a TreatAsLocalProperty
    // token. Per M4 review 5 finding 1: DisallowedRepoBuildProperties ∪ Expected,
    // so a consumer that lists an expected prop (AnalysisLevel, Nullable, ...) in
    // TreatAsLocalProperty is still caught, but a build file that merely sets one
    // (e.g. <AnalysisLevel>latest-recommended</AnalysisLevel>) is not flagged as a
    // gate token.
    private static readonly IReadOnlySet<string> _treatAsLocalGateNames = BuildTreatAsLocalGateNames();

    private static IReadOnlySet<string> BuildTreatAsLocalGateNames()
    {
        HashSet<string> names = new(BuildFileScanner.DisallowedRepoBuildProperties, StringComparer.OrdinalIgnoreCase);
        foreach (string prop in ProjectPropertyNames.Expected)
        {
            _ = names.Add(prop);
        }

        return names;
    }

    public static IReadOnlyList<XmlFinding> Scan(string file)
    {
        List<XmlFinding> findings = [];

        XDocument document;
        try
        {
            using FileStream stream = File.OpenRead(file);
            document = XDocument.Load(stream, LoadOptions.SetLineInfo);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or System.Xml.XmlException)
        {
            findings.Add(new XmlFinding(BuildPropRuleId,
                "not well-formed; the gate cannot check it",
                Line: 1, Column: 1));
            return findings;
        }

        XElement? root = document.Root;
        if (root is null)
        {
            return findings;
        }

        string rootLocalName = root.Name.LocalName;

        // nuget.config is the only build-config file whose root is <configuration>; MSBuild
        // files have root <Project>. The two grammars have different stop-gap tokens.
        if (string.Equals(rootLocalName, "configuration", StringComparison.OrdinalIgnoreCase))
        {
            ScanNuGetConfig(root, findings);
            return findings;
        }

        if (!string.Equals(rootLocalName, "Project", StringComparison.OrdinalIgnoreCase))
        {
            return findings;
        }

        ScanMsBuildProject(root, findings);
        return findings;
    }

    private static void ScanMsBuildProject(XElement project, List<XmlFinding> findings)
    {
        // Per M4 fix 12 finding 2: TreatAsLocalProperty is an attribute on the root
        // <Project>, not an element. Read it once on the root and emit one finding per
        // token that names a gate property.
        EmitTreatAsLocalPropertyFinding(project, findings);

        // Per M4 review 4 finding 1: walk every descendant once. Each producer below is
        // responsible for matching the exact element/attribute/text shape and reporting
        // its own line/column from IXmlLineInfo. The gate-token scan covers element
        // local name, attribute value, and text node (the new bits per finding 1);
        // the disjoint shape scanners (Import / Sdk / PackageReference) sit
        // alongside. Order is preserved (document order) so the SARIF report's
        // findings appear top-to-bottom.
        foreach (XElement element in project.DescendantsAndSelf())
        {
            XName name = element.Name;
            if (string.Equals(name.LocalName, "Import", StringComparison.OrdinalIgnoreCase))
            {
                EmitSdkImportFinding(element, findings);
            }
            else if (string.Equals(name.LocalName, "Sdk", StringComparison.OrdinalIgnoreCase))
            {
                EmitSdkElementFinding(element, findings);
            }
            else if (string.Equals(name.LocalName, "PackageReference", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name.LocalName, "PackageVersion", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name.LocalName, "GlobalPackageReference", StringComparison.OrdinalIgnoreCase))
            {
                EmitCompilerToolsetFinding(element, findings);
            }

            // Per M4 review 4 finding 1: every element is also scanned for gate
            // tokens (element local name, attribute value, text node). The
            // matchers check Sy11aLint* / _Sy11aLint* / sy11a-lint (regex with
            // (?<![\w]) / (?![\w]) boundaries) and every name in
            // DisallowedRepoBuildProperties + ProjectPropertyNames.Expected. The
            // build-file callers drop findings exempt for the lint targets file.
            // Per case 0006 step 2 point 7 the same scan covers Sy11aInject* /
            // _Sy11aInject* / "sy11a.inject" - the inject's gate tokens.
            EmitGateTokenFinding(element, findings);
        }
    }

    private static void ScanNuGetConfig(XElement root, List<XmlFinding> findings)
    {
        // nuget.config shape (case-insensitive): <configuration><packageSources><add
        // key="..." value="..." /></packageSources>... The globalPackagesFolder key
        // usually lives under <config> but can also be a direct child of <configuration>.
        // Walk every <add> descendant; the key attribute decides.
        foreach (XElement add in root.Descendants()
            .Where(e => string.Equals(e.Name.LocalName, "add", StringComparison.OrdinalIgnoreCase)))
        {
            string? key = ReadAttribute(add, "key");
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            if (string.Equals(key, "globalPackagesFolder", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "repositoryPath", StringComparison.OrdinalIgnoreCase))
            {
                string message = $"the repository must not move the global packages folder; remove the `add key=\"{key}\"` line";
                findings.Add(new XmlFinding(BuildPropRuleId, message,
                    Line: GetLine(add), Column: GetColumn(add, "key")));
            }
        }

        ScanPackageSources(root, findings);
        ScanPackageSourceMapping(root, findings);
        ScanDisabledPackageSources(root, findings);
    }

    // Per operator decision 2026-10-11: the known package sources are exactly the two
    // URLs above. Every <add> that is a direct child of <packageSources> whose value
    // is not one of them (local paths, file://, UNC, any other URL) is SY-BUILDPROP at
    // that <add> line, column of the value. And without <clear /> as a child of
    // <packageSources> (or with no <packageSources> element at all), user- and
    // machine-level sources are merged in: also SY-BUILDPROP. Nested nuget.config
    // files are held to the same rule (each file is scanned with this path).
    //
    // Fix round 2 (security review): the old FindChildElement returned only the first
    // case-insensitive <packageSources> child, so a second section, or one spelled
    // differently (PackageSources, packagesources), was never inspected and a rogue
    // feed passed the gate. Fail closed: every direct child matching case-insensitively
    // counts -- the unknown-source check and CollectSourceUrls read the union -- each
    // section after the first is "more than one", and a name that matches only
    // case-insensitively (section, entry, or read attribute) is its own finding, since
    // NuGet matches section and attribute names exactly while this scanner's readers
    // fall back to a case-insensitive match; the two readings must not be able to
    // diverge. Such an entry is still processed (an ADD with an unknown value is also
    // an unknown source). The file counts as cleared only when an exact-case
    // <packageSources> holds an exact-case <clear />; the "no clear" finding sits on
    // the first section, and at 1:1 when there is no section at all.
    private static void ScanPackageSources(XElement root, List<XmlFinding> findings)
    {
        List<XElement> sections = CollectChildElements(root, "packageSources");
        EmitSectionFindings(sections, "packageSources", findings);

        bool cleared = sections.Exists(section => IsExactLocalName(section, "packageSources")
            && section.Elements().Any(e => IsExactLocalName(e, "clear")));
        if (sections.Count is 0)
        {
            findings.Add(new XmlFinding(BuildPropRuleId, NoClearMessage, Line: 1, Column: 1));
        }
        else if (!cleared)
        {
            XElement first = sections[0];
            findings.Add(new XmlFinding(BuildPropRuleId, NoClearMessage,
                Line: GetLine(first), Column: GetColumn(first)));
        }

        foreach (XElement section in sections)
        {
            foreach (XElement add in NamedChildren(section, "add"))
            {
                EmitAddEntryCasingFindings(add, findings);

                string? value = ReadAttribute(add, "value");
                if (value is null || IsKnownSourceUrl(value))
                {
                    continue;
                }

                string message = $"package source \"{ReadAttribute(add, "key")}\" ({value}) is not a known source; only {TrustedSources.NuGetOrgUrl} and {TrustedSources.Sy11aGitHubUrl} are allowed";
                findings.Add(new XmlFinding(BuildPropRuleId, message,
                    Line: GetLine(add), Column: GetColumn(add, "value")));
            }

            foreach (XElement clear in NamedChildren(section, "clear"))
            {
                EmitLocalNameCasingFinding(clear, "clear", findings);
            }

            EmitPackageSourcesRemoveFindings(section, findings);
        }
    }

    // Per operator decision 2026-10-11 (via the maintainer's queue): every
    // <remove> under <packageSources> hides a known source from the restore and
    // is SY-BUILDPROP at that <remove>, naming its key. The policy allows exactly
    // the two known sources, cleared and listed; a remove unlists one.
    private static void EmitPackageSourcesRemoveFindings(XElement section, List<XmlFinding> findings)
    {
        foreach (XElement remove in NamedChildren(section, "remove"))
        {
            EmitLocalNameCasingFinding(remove, "remove", findings);
            EmitAttributeCasingFinding(remove, "key", findings);

            string? removedKey = ReadAttribute(remove, "key");
            string message = string.IsNullOrEmpty(removedKey)
                ? "packageSources has a <remove> with no key; the known sources must stay listed"
                : $"packageSources removes source \"{removedKey}\"; the known sources must stay listed";
            findings.Add(new XmlFinding(BuildPropRuleId, message,
                Line: GetLine(remove),
                Column: GetColumn(remove, string.IsNullOrEmpty(removedKey) ? null : "key")));
        }
    }

    // Per operator decision 2026-10-11: under <packageSourceMapping> each
    // <packageSource key="K"> holds <package pattern="P"/> entries. A pattern is an
    // exact id or a prefix ending in '*' ('*' alone matches every id); matching is
    // case-insensitive; for a given id the most specific matching pattern wins (exact
    // beats any prefix, longer prefix beats shorter) and the id may come from every
    // key that holds that winning pattern. For each trusted analyzer id
    // (PackageLocation.TrustedAnalyzerPackageIds): a winning key that routes the id to
    // a URL other than its canonical one - through the same file's
    // <packageSources><add key=...> - is SY-BUILDPROP at that <package pattern> line,
    // column of the pattern. A key that does not resolve in the same file counts as
    // another source: also a finding. Per fix-round 1 (LOW): a key with several <add>
    // lines in <packageSources> routes canonically only when every value for it,
    // trimmed, equals the canonical URL; the finding names the first non-canonical
    // value. No mapping element: no finding.
    //
    // Fix round 2 (security review): like ScanPackageSources, every direct child
    // matching "packageSourceMapping" case-insensitively counts; the pattern list is
    // the union over all of them, and extra or differently-cased sections (and their
    // entries and key/pattern attributes) are findings, so a rogue mapping in a
    // second or differently-spelled section cannot pass unseen.
    private static void ScanPackageSourceMapping(XElement root, List<XmlFinding> findings)
    {
        List<XElement> mappings = CollectChildElements(root, "packageSourceMapping");
        EmitSectionFindings(mappings, "packageSourceMapping", findings);

        List<(XElement Element, string Key, string Pattern)> patterns = CollectMappingPatterns(mappings, findings);
        if (patterns.Count is 0)
        {
            return;
        }

        Dictionary<string, List<string>> sourceUrls = CollectSourceUrls(root);
        foreach (string id in PackageLocation.TrustedAnalyzerPackageIds)
        {
            EmitTrustedIdMappingFindings(id, patterns, sourceUrls, findings);
        }
    }

    // Per operator decision 2026-10-11 (via the maintainer's queue): every <add>
    // under <disabledPackageSources> whose value, trimmed, is "true"
    // (case-insensitive) hides a known source from the restore and is SY-BUILDPROP
    // at that <add>, naming the key; the policy allows exactly the two known
    // sources, so they must stay enabled. A <clear /> is allowed (it re-enables
    // sources), and a value that is not "true" is not a disable. Like
    // ScanPackageSources: every direct child matching "disabledPackageSources"
    // case-insensitively counts, a section after the first is "more than one", and
    // differently-cased sections, entries, or key/value attributes are findings.
    private static void ScanDisabledPackageSources(XElement root, List<XmlFinding> findings)
    {
        List<XElement> sections = CollectChildElements(root, "disabledPackageSources");
        EmitSectionFindings(sections, "disabledPackageSources", findings);

        foreach (XElement section in sections)
        {
            EmitDisabledAddFindings(section, findings);
        }
    }

    private static void EmitDisabledAddFindings(XElement section, List<XmlFinding> findings)
    {
        foreach (XElement add in NamedChildren(section, "add"))
        {
            EmitAddEntryCasingFindings(add, findings);

            string? value = ReadAttribute(add, "value");
            if (value is null || !string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string message = $"disabledPackageSources disables \"{ReadAttribute(add, "key")}\"; the known sources must stay enabled";
            findings.Add(new XmlFinding(BuildPropRuleId, message,
                Line: GetLine(add), Column: GetColumn(add)));
        }
    }

    private static List<(XElement Element, string Key, string Pattern)> CollectMappingPatterns(
        List<XElement> mappings, List<XmlFinding> findings)
    {
        List<(XElement Element, string Key, string Pattern)> patterns = [];
        foreach (XElement mapping in mappings)
        {
            foreach (XElement packageSource in NamedChildren(mapping, "packageSource"))
            {
                EmitLocalNameCasingFinding(packageSource, "packageSource", findings);
                EmitAttributeCasingFinding(packageSource, "key", findings);

                string? sourceKey = ReadAttribute(packageSource, "key");
                if (string.IsNullOrEmpty(sourceKey))
                {
                    continue;
                }

                foreach (XElement package in NamedChildren(packageSource, "package"))
                {
                    EmitLocalNameCasingFinding(package, "package", findings);
                    EmitAttributeCasingFinding(package, "pattern", findings);

                    string? pattern = ReadAttribute(package, "pattern");
                    if (!string.IsNullOrEmpty(pattern))
                    {
                        patterns.Add((package, sourceKey, pattern));
                    }
                }
            }
        }

        return patterns;
    }

    // Resolve each packageSource key through the same file's <packageSources><add
    // key=...> (direct children). Per fix-round 1 (LOW): NuGet's handling of a
    // duplicate key in one file is not something to rely on, so every value is
    // collected per key and the mapping check fails closed (see ResolveSourceRoute).
    // Per fix round 2: the map is the union over every case-insensitive
    // <packageSources> child, so an add hidden in a second or differently-cased
    // section still resolves (and is reported) instead of being invisible.
    private static Dictionary<string, List<string>> CollectSourceUrls(XElement root)
    {
        Dictionary<string, List<string>> sourceUrls = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (XElement packageSources in CollectChildElements(root, "packageSources"))
        {
            foreach (XElement add in NamedChildren(packageSources, "add"))
            {
                string? key = ReadAttribute(add, "key");
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                string value = ReadAttribute(add, "value") ?? string.Empty;
                if (!sourceUrls.TryGetValue(key, out List<string>? values))
                {
                    values = [];
                    sourceUrls.Add(key, values);
                }

                values.Add(value);
            }
        }

        return sourceUrls;
    }

    // Per fix-round 1 (LOW): fail closed on a duplicate <add> key. The key routes the
    // trusted id canonically only when every recorded value for it, trimmed, equals
    // the canonical URL (OrdinalIgnoreCase); otherwise the first non-canonical value
    // is named in the finding. A key with no <add> in this file stays "an unresolved
    // source", as before.
    private static (string? Routed, bool IsCanonical) ResolveSourceRoute(
        Dictionary<string, List<string>> sourceUrls, string key, string canonical)
    {
        if (!sourceUrls.TryGetValue(key, out List<string>? values))
        {
            return (null, false);
        }

        string? firstNonCanonical = null;
        foreach (string value in values)
        {
            string trimmed = value.Trim();
            if (string.Equals(trimmed, canonical, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            firstNonCanonical ??= trimmed;
        }

        return firstNonCanonical is null ? (canonical, true) : (firstNonCanonical, false);
    }

    private static void EmitTrustedIdMappingFindings(string id,
        List<(XElement Element, string Key, string Pattern)> patterns,
        Dictionary<string, List<string>> sourceUrls, List<XmlFinding> findings)
    {
        int best = -1;
        foreach ((_, _, string pattern) in patterns)
        {
            if (TryPatternSpecificity(pattern, id, out int specificity) && specificity > best)
            {
                best = specificity;
            }
        }

        if (best < 0)
        {
            return;
        }

        string canonical = string.Equals(id, TrustedSources.Sy11aAnalyzersPackageId, StringComparison.OrdinalIgnoreCase)
            ? TrustedSources.Sy11aGitHubUrl
            : TrustedSources.NuGetOrgUrl;
        foreach ((XElement element, string key, string pattern) in patterns)
        {
            if (!TryPatternSpecificity(pattern, id, out int specificity) || specificity != best)
            {
                continue;
            }

            (string? routed, bool isCanonical) = ResolveSourceRoute(sourceUrls, key, canonical);
            if (isCanonical)
            {
                continue;
            }

            string message = $"pattern \"{pattern}\" under source \"{key}\" routes the trusted analyzer {id} to {routed ?? "an unresolved source"}; it may come only from {canonical}";
            findings.Add(new XmlFinding(BuildPropRuleId, message,
                Line: GetLine(element), Column: GetColumn(element, "pattern")));
        }
    }

    // NuGet pattern semantics: an exact id, or a prefix ending in '*'. Matching is
    // case-insensitive. Specificity: an exact id is the most specific; a prefix's
    // specificity is its length ('*' alone -> 0). False when the pattern does not
    // match the id.
    private static bool TryPatternSpecificity(string pattern, string id, out int specificity)
    {
        specificity = -1;
        if (pattern.Length is 0)
        {
            return false;
        }

        if (pattern[^1] is '*')
        {
            string prefix = pattern[..^1];
            if (!id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            specificity = prefix.Length;
            return true;
        }

        if (!string.Equals(pattern, id, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        specificity = int.MaxValue;
        return true;
    }

    // A known source: the value trimmed, compared OrdinalIgnoreCase against one of
    // the two URLs. No trailing-slash normalisation.
    private static bool IsKnownSourceUrl(string value)
    {
        string trimmed = value.Trim();
        return trimmed.Length > 0
            && (string.Equals(trimmed, TrustedSources.NuGetOrgUrl, StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, TrustedSources.Sy11aGitHubUrl, StringComparison.OrdinalIgnoreCase));
    }

    // Fix round 2: every direct child whose local name matches case-insensitively
    // (document order), not just the first. NuGet reads these section names
    // case-sensitively, so a differently-spelled section is invisible to NuGet but
    // was invisible to the scanner too; now it is inspected and reported.
    private static List<XElement> CollectChildElements(XElement parent, string localName)
    {
        List<XElement> elements = [];
        foreach (XElement element in parent.Elements())
        {
            if (string.Equals(element.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase))
            {
                elements.Add(element);
            }
        }

        return elements;
    }

    // The case-insensitive direct children of <parent> named <localName>, in
    // document order: the one traversal every packageSources/add/remove/clear/
    // packageSource/package loop walks, so the section scans cannot drift. Built
    // on CollectChildElements so a single child-enumeration core owns the walk
    // and the two shapes cannot drift.
    private static IEnumerable<XElement> NamedChildren(XElement parent, string localName) =>
        CollectChildElements(parent, localName);

    private static bool IsExactLocalName(XElement element, string localName) =>
        string.Equals(element.Name.LocalName, localName, StringComparison.Ordinal);

    // Fix round 2: a section after the first is ambiguous (NuGet's read of several
    // sections is not something to rely on) and a name matching only case-insensitively
    // is read by this scanner but not by NuGet; both are SY-BUILDPROP at the element.
    private static void EmitSectionFindings(List<XElement> sections, string localName, List<XmlFinding> findings)
    {
        for (int i = 0; i < sections.Count; i++)
        {
            XElement section = sections[i];
            if (!IsExactLocalName(section, localName))
            {
                EmitLocalNameCasingFinding(section, localName, findings);
            }

            if (i > 0)
            {
                findings.Add(new XmlFinding(BuildPropRuleId,
                    $"more than one <{localName}> section; keep one",
                    Line: GetLine(section), Column: GetColumn(section)));
            }
        }
    }

    // The same spelling rule for the entries inside a section (clear, add,
    // packageSource, package): the caller still processes such an entry (an ADD with
    // an unknown value is also an unknown source), so neither reading of the casing
    // lets a source through.
    private static void EmitLocalNameCasingFinding(XElement element, string localName, List<XmlFinding> findings)
    {
        if (IsExactLocalName(element, localName))
        {
            return;
        }

        findings.Add(new XmlFinding(BuildPropRuleId,
            $"<{element.Name.LocalName}> must be spelled {localName}; {CasingMessageTail}",
            Line: GetLine(element), Column: GetColumn(element)));
    }

    // The same spelling rule for the attributes the check reads (key, value,
    // pattern): ReadAttribute falls back to a case-insensitive match while NuGet
    // reads the name exactly, so the scanner and NuGet could take different values.
    private static void EmitAttributeCasingFinding(XElement element, string attributeName, List<XmlFinding> findings)
    {
        foreach (XAttribute attribute in element.Attributes())
        {
            if (string.Equals(attribute.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(attribute.Name.LocalName, attributeName, StringComparison.Ordinal))
            {
                findings.Add(new XmlFinding(BuildPropRuleId,
                    $"the attribute {attribute.Name.LocalName} must be spelled {attributeName}; {CasingMessageTail}",
                    Line: GetLine(element), Column: GetColumn(element, attributeName)));
            }
        }
    }

    private static void EmitAddEntryCasingFindings(XElement add, List<XmlFinding> findings)
    {
        EmitLocalNameCasingFinding(add, "add", findings);
        EmitAttributeCasingFinding(add, "key", findings);
        EmitAttributeCasingFinding(add, "value", findings);
    }

    private static void EmitSdkImportFinding(XElement import, List<XmlFinding> findings)
    {
        string? sdk = ReadAttribute(import, "Sdk");
        string? projectAttr = ReadAttribute(import, "Project");

        // Per M4 fix 12 finding 3: an Import with a Sdk attribute (an SDK-style
        // import) cannot have expression markers in Sdk or Project -- the gate cannot
        // evaluate. Per M4 review 4 finding 7: a plain file Import (no Sdk attribute)
        // is treated as a normal file import; the brief is explicit that file imports
        // by path are normal and that imports from outside the repository are a
        // documented hole. So the expression check is dropped for plain file imports
        // and kept for Sdk imports, <Sdk> elements, and package items.
        if (!string.IsNullOrEmpty(sdk))
        {
            if (ContainsExpression(sdk))
            {
                findings.Add(new XmlFinding(BuildPropRuleId, CannotEvaluateMessage,
                    Line: GetLine(import), Column: GetColumn(import, "Sdk")));
            }

            if (!string.IsNullOrEmpty(projectAttr) && ContainsExpression(projectAttr))
            {
                findings.Add(new XmlFinding(BuildPropRuleId, CannotEvaluateMessage,
                    Line: GetLine(import), Column: GetColumn(import, "Project")));
            }
        }

        if (string.IsNullOrEmpty(sdk) || !IsMicrosoftNetSdkFamily(sdk))
        {
            return;
        }

        if (string.IsNullOrEmpty(projectAttr))
        {
            return;
        }

        if (!projectAttr.EndsWith("Sdk.targets", StringComparison.OrdinalIgnoreCase)
            && !projectAttr.EndsWith("Sdk.props", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        findings.Add(new XmlFinding(BuildPropRuleId,
            "an explicit Import of Sdk.targets/Sdk.props imports the SDK a second time and overrides the gate's recorded properties; remove the Import",
            Line: GetLine(import), Column: GetColumn(import, "Sdk")));
    }

    private static void EmitSdkElementFinding(XElement sdkElement, List<XmlFinding> findings)
    {
        string? name = ReadAttribute(sdkElement, "Name");
        if (!string.IsNullOrEmpty(name) && ContainsExpression(name))
        {
            findings.Add(new XmlFinding(BuildPropRuleId, CannotEvaluateMessage,
                Line: GetLine(sdkElement), Column: GetColumn(sdkElement, "Name")));
        }

        if (string.IsNullOrEmpty(name) || !IsMicrosoftNetSdkFamily(name))
        {
            return;
        }

        findings.Add(new XmlFinding(BuildPropRuleId,
            $"an explicit <Sdk Name=\"{name}\"/> re-imports the SDK a second time and overrides the gate's recorded properties; remove the element",
            Line: GetLine(sdkElement), Column: GetColumn(sdkElement, "Name")));
    }

    private static void EmitCompilerToolsetFinding(XElement element, List<XmlFinding> findings)
    {
        // Per M4 fix 12 finding 3 + M4 review 4 finding 10: Include is checked first,
        // then Update if Include is empty. Per finding 10: when Include is non-empty,
        // Update is a "Version" override on the included packages, so the
        // disallowed-compiler check is the same on either attribute - but a single
        // PackageReference element can carry both (e.g. Include="X" Update="X,Y").
        // Both are read and each multi-value list is checked against
        // _disallowedCompilerPackageIds. The raw value is also checked for $(/@(/%(
        // expression markers: if any are present, the scanner cannot evaluate the
        // attribute and reports it as SY-BUILDPROP at that line (the Include column).
        string? include = ReadAttribute(element, "Include");
        string? update = ReadAttribute(element, "Update");
        if (string.IsNullOrEmpty(include) && string.IsNullOrEmpty(update))
        {
            return;
        }

        if (!string.IsNullOrEmpty(include) && ContainsExpression(include))
        {
            findings.Add(new XmlFinding(BuildPropRuleId, CannotEvaluateMessage,
                Line: GetLine(element), Column: GetColumn(element, "Include")));
            return;
        }

        if (!string.IsNullOrEmpty(update) && ContainsExpression(update))
        {
            findings.Add(new XmlFinding(BuildPropRuleId, CannotEvaluateMessage,
                Line: GetLine(element), Column: GetColumn(element, "Update")));
            return;
        }

        foreach (string item in EnumerateSemicolonTokens(include ?? string.Empty))
        {
            if (_disallowedCompilerPackageIds.Contains(item))
            {
                findings.Add(new XmlFinding(BuildPropRuleId,
                    $"{item} replaces the SDK's compiler with a foreign toolset; remove the PackageReference",
                    Line: GetLine(element), Column: GetColumn(element, "Include")));
                return;
            }
        }

        foreach (string item in EnumerateSemicolonTokens(update ?? string.Empty))
        {
            if (_disallowedCompilerPackageIds.Contains(item))
            {
                findings.Add(new XmlFinding(BuildPropRuleId,
                    $"{item} replaces the SDK's compiler with a foreign toolset; remove the PackageReference",
                    Line: GetLine(element), Column: GetColumn(element, "Update")));
                return;
            }
        }
    }

    private static void EmitTreatAsLocalPropertyFinding(XElement project, List<XmlFinding> findings)
    {
        // Per M4 fix 12 finding 2: TreatAsLocalProperty is an attribute on the root
        // <Project>, not an element body. Read the attribute (name matched
        // case-insensitively), split on ';', trim each token, and check each name
        // against IsGatePropertyName.
        foreach (XAttribute attribute in project.Attributes())
        {
            if (!string.Equals(attribute.Name.LocalName, "TreatAsLocalProperty", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (string token in EnumerateSemicolonTokens(attribute.Value))
            {
                if (!IsGatePropertyName(token))
                {
                    continue;
                }

                findings.Add(new XmlFinding(BuildPropRuleId,
                    $"TreatAsLocalProperty names gate property {token}; remove the attribute or stop using it on this property",
                    Line: GetLine(project), Column: GetColumn(project, "TreatAsLocalProperty")));
            }
        }
    }

    // Per M4 review 4 finding 1: report one SY-BUILDPROP finding per gate-token
    // hit across the element's local name, every attribute value, and every
    // text node. Element local names are matched with prefix / equality rules
    // (a whole identifier); attribute values and text nodes are matched with a
    // whole-identifier regex (boundaries on both sides via (?<![\w]) /
    // (?![\w])). Duplicates are allowed at this layer; the calling code in
    // BuildFileScanner has the byte-match exemption filter that drops the
    // exempted ones for the lint targets file (it does so before the SARIF
    // dedup sees them, so no duplicate findings appear for the self check).
    private static void EmitGateTokenFinding(XElement element, List<XmlFinding> findings)
    {
        string localName = element.Name.LocalName;
        if (IsGateElementName(localName))
        {
            findings.Add(new XmlFinding(BuildPropRuleId,
                $"{localName} is a gate token; remove the element",
                Line: GetLine(element), Column: GetColumn(element)));
        }

        foreach (XAttribute attribute in element.Attributes())
        {
            CheckGateTokensInValue(attribute.Value, element, attribute.Name.LocalName, findings);
        }

        // Text nodes: only emit when the element is leaf (no child elements)
        // and has non-empty text. Composite elements' text is broken up across
        // XText children, which we iterate in document order so each text node
        // reports its own line/column via IXmlLineInfo.
        if (element.HasElements)
        {
            return;
        }

        foreach (XText text in element.Nodes().OfType<XText>())
        {
            string value = text.Value;
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            CheckGateTokensInValue(value, element, textColumnOwnerName: null, findings, textNode: text);
        }
    }

    // Whole-identifier match on an attribute value or text node. Hits emit one
    // finding each, with line/column from the XObject that owns the hit. The
    // line/column for an attribute value comes from the attribute (the column
    // of the value starts at the opening quote); for a text node it comes from
    // the XText itself.
    private static void CheckGateTokensInValue(string value, XElement owningElement,
        string? textColumnOwnerName, List<XmlFinding> findings, XText? textNode = null)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        // The regex covers Sy11aLint*, _Sy11aLint* and the literal "sy11a-lint"
        // (plus Sy11aInject*, _Sy11aInject* and the literal "sy11a.inject"
        // per case 0006 step 2 point 7); the left boundary is enforced in
        // GateTokenHits.
        foreach (string hit in GateTokenHits(value))
        {
            findings.Add(new XmlFinding(BuildPropRuleId,
                $"{hit} is a gate token; remove the value or move it to where the package sets it",
                Line: GetLine(owningElement),
                Column: GetColumnFromMatch(owningElement, textColumnOwnerName, textNode)));
        }

        // Each name in DisallowedRepoBuildProperties / ProjectPropertyNames.Expected
        // is checked as a whole identifier. Walk the value at word boundaries
        // (whitespace, ';', ',', '|', '$', '(', ')') and test each candidate.
        foreach (TokenHit hit in EnumerateWordBoundaryHits(value))
        {
            findings.Add(new XmlFinding(BuildPropRuleId,
                $"{hit.Value} is set or used; remove the line or move the property to where the package sets it",
                Line: GetLine(owningElement),
                Column: GetColumnFromMatch(owningElement, textColumnOwnerName, textNode)));
        }
    }

    // Splits the value at MSBuild / NuGet / configuration separators (whitespace,
    // ';', ',', '|', the start/end of the value, and the parentheses around
    // expressions) so each candidate token can be checked for membership in the
    // gate-property-name set. The returned record is the candidate plus the
    // index inside the value (so callers can compute a column when needed).
    //
    // MSBuild / NuGet property references inside $( ... ) / @( ... ) / %( ... )
    // are NOT gate-token hits: the scanner cannot evaluate the expression, so
    // naming a gate property inside the parentheses is the consumer reading the
    // recorded value (e.g. Version="$(Sy11aAnalyzersVersion)"), not setting it.
    // The shape scanner reports $( expressions separately as "cannot evaluate";
    // this scanner stays quiet on the inner name so the gate does not
    // double-report the same line. Bare occurrences outside the parentheses
    // (e.g. <Sy11aAnalyzersVersion>...</Sy11aAnalyzersVersion> element opens)
    // still fire.
    private static IEnumerable<TokenHit> EnumerateWordBoundaryHits(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            yield break;
        }

        int i = 0;
        int n = value.Length;
        int expressionDepth = 0;
        while (i < n)
        {
            if (IsTokenSeparator(value[i]))
            {
                // The expression prefix markers (the $ / @ / % before ( ) enter
                // expression mode and stay there until the matching ) is
                // consumed. Inside expression mode every candidate is a property /
                // item / metadata reference, not a setter, so the gate-token
                // check stays silent.
                if (expressionDepth > 0 && value[i] == ')')
                {
                    expressionDepth--;
                    i++;
                    continue;
                }

                if (value[i] == '(' && i > 0 && value[i - 1] is '$' or '@' or '%')
                {
                    expressionDepth++;
                }

                i++;
                continue;
            }

            int start = i;
            while (i < n && !IsTokenSeparator(value[i]))
            {
                i++;
            }

            if (expressionDepth > 0)
            {
                continue;
            }

            string token = value[start..i];
            if (token.Length is 0)
            {
                continue;
            }

            if (_gatePropertyNames.Contains(token))
            {
                yield return new TokenHit(token, start);
            }
        }
    }

    private readonly record struct TokenHit(string Value, int Index);

    // Returns true for the MSBuild / NuGet separators the scanner should treat
    // as token boundaries: whitespace, ';', ',', '|', '"', '\'', parentheses,
    // and '=' (per M4 review 5 finding 4: MSBuild lets a property list name
    // its values as `Name=value`, e.g. `<MSBuild Properties="ErrorLog=x;
    // CustomAfterDirectoryBuildTargets=y"/>`; without '=' the right-hand side
    // is split off the name but the values stay attached, and the latter
    // names would slip past the gate-token check). Skipping names inside
    // $(/@(%/ expressions keeps existing callers like `$(NuGetPackageRoot)`
    // / `_Sy11aLint*` quiet.
    private static bool IsTokenSeparator(char c)
    {
        return char.IsWhiteSpace(c)
            || c is ';' or ',' or '|' or '"' or '\'' or '(' or ')' or '=';
    }

    // Column for an attribute-value match is the column of that attribute (the
    // opening quote of the value, line/position from the XAttribute). For a
    // text node it is the column of the XText. For the element-local-name
    // match it is the column of the element itself.
    private static int GetColumnFromMatch(XElement element, string? attributeName, XText? textNode)
    {
        if (textNode is not null)
        {
            System.Xml.IXmlLineInfo info = textNode;
            return info.HasLineInfo() ? info.LinePosition : 1;
        }

        if (attributeName is not null)
        {
            return GetColumn(element, attributeName);
        }

        return GetColumn(element);
    }

    // Walks `value` for gate-token hits and yields each one as a string. The
    // candidate regex (GateTokenCandidateRegex) has no left lookbehind, so the
    // left boundary has to be checked here. A candidate whose preceding
    // character is an ASCII letter, digit or underscore is rejected: the
    // candidate sits inside another identifier (e.g. "xSy11aLintFoo" must
    // not be reported as "Sy11aLintFoo"). On rejection we resume at
    // match.Index + 1 (not match.Index + match.Length) so a later, valid
    // hit starting a few characters further on is still found. On acceptance
    // we yield the hit and resume at match.Index + match.Length; the right
    // boundary is implicit in the candidate regex itself (`sy11a-lint` and
    // `sy11a.inject` are literals, and `_?Sy11a(?:Lint|Inject)[A-Za-z0-9_]*`
    // ends at the first non-identifier character). The yielded hits are
    // byte-identical to the old (?<![A-Za-z0-9_])-anchored regex's hits in
    // document order.
    internal static IEnumerable<string> GateTokenHits(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            yield break;
        }

        int start = 0;
        while (start <= value.Length)
        {
            Match match = GateTokenCandidateRegex.Match(value, start);
            if (!match.Success)
            {
                yield break;
            }

            if (match.Index > 0 && IsGateTokenLeftBoundaryChar(value[match.Index - 1]))
            {
                start = match.Index + 1;
                continue;
            }

            yield return match.Value;
            start = match.Index + match.Length;
        }
    }

    // True for exactly the ASCII identifier-continuation characters the old
    // `(?<![A-Za-z0-9_])` lookbehind rejects. Using char.IsLetterOrDigit
    // would also accept non-ASCII letters/digits, which would change hit
    // positions for inputs the old regex did not accept (e.g. a Greek
    // letter preceding a token).
    private static bool IsGateTokenLeftBoundaryChar(char c) =>
        c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_';

    // Element-name match: same rule as before (prefix on Sy11aLint or exact
    // match on a name in DisallowedRepoBuildProperties / ProjectPropertyNames.
    // Expected). Element names almost never look like Sy11aLint* in production
    // code; this exists so a malicious <Sy11aLintOverride/> or <ErrorLog/>
    // element is reported at its line, not silently passed through. The
    // prefix also catches Sy11aInject* (case 0006 step 2 point 7): a
    // malicious <Sy11aInjectFile/> element is otherwise outside the scan.
    internal static bool IsGateElementName(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (name.StartsWith("Sy11aLint", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Sy11aInject", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return _gatePropertyNames.Contains(name);
    }

    // True if the value contains one of the MSBuild expression markers ($(, @(, %().
    // Per M4 fix 12 finding 3: the gate cannot evaluate these (the file may resolve at
    // build time, but the recorded scan runs once on the source text), so any attribute
    // value that names one is a SY-BUILDPROP signal.
    private static bool ContainsExpression(string value)
    {
        return value.Contains("$(", StringComparison.Ordinal)
            || value.Contains("@(", StringComparison.Ordinal)
            || value.Contains("%(", StringComparison.Ordinal);
    }

    // Sdk names arrive in two shapes:
    //   Sdk="Microsoft.NET.Sdk"
    //   Sdk="Microsoft.NET.Sdk/8.0.100"           -- with an explicit version
    //   Sdk="Microsoft.NET.Sdk.Web"                -- a specific SDK subfamily
    // Drop the /version, then accept Microsoft.NET.Sdk exactly or any Microsoft.NET.Sdk.*
    // prefix (case-insensitive, per MSBuild).
    private static bool IsMicrosoftNetSdkFamily(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        int slashAt = name.IndexOf('/', StringComparison.Ordinal);
        string trimmed = slashAt < 0 ? name : name[..slashAt];
        trimmed = trimmed.Trim();

        return string.Equals(trimmed, MicrosoftNetSdk, StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith(SdkFamilyPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> EnumerateSemicolonTokens(string body)
    {
        foreach (string token in body.Split(';'))
        {
            string trimmed = token.Trim();
            if (trimmed.Length > 0)
            {
                yield return trimmed;
            }
        }
    }

    private static bool IsGatePropertyName(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        // Per M4 review 4 finding 11: the redundant literal list is gone (its names
        // live in DisallowedRepoBuildProperties already) and the Sy11aLint prefix
        // catches every _Sy11aLint* / Sy11aLint* gate token. The membership test
        // uses the broader _treatAsLocalGateNames (DisallowedRepoBuildProperties ∪
        // ProjectPropertyNames.Expected) per M4 review 5 finding 1: a
        // TreatAsLocalProperty token that names an entry of ProjectPropertyNames.
        // Expected is still a gate-property conflict (the consumer is saying "stop
        // tracking this value"), so the broader set is the correct check here,
        // while the narrower _gatePropertyNames gates the per-element / per-
        // attribute scan above. The same prefix covers Sy11aInject* / _Sy11aInject*
        // per case 0006 step 2 point 7.
        if (name.StartsWith("Sy11aLint", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Sy11aInject", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return _treatAsLocalGateNames.Contains(name);
    }

    private static string? ReadAttribute(XElement element, string attributeName)
    {
        XAttribute? attribute = element.Attribute(XName.Get(attributeName));
        if (attribute is null)
        {
            // MSBuild attribute names are case-insensitive but XName.Get is case-sensitive
            // on the local name; walk attributes to find a case-insensitive match.
            foreach (XAttribute candidate in element.Attributes())
            {
                if (string.Equals(candidate.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate.Value;
                }
            }
            return null;
        }

        return attribute.Value;
    }

    private static int GetLine(XElement element)
    {
        System.Xml.IXmlLineInfo info = element;
        return info.HasLineInfo() ? info.LineNumber : 1;
    }

    private static int GetColumn(XElement element, string? attributeName = null)
    {
        System.Xml.IXmlLineInfo? info = attributeName is null
            ? element
            : FindAttribute(element, attributeName);
        if (info is null)
        {
            return 1;
        }

        return info.HasLineInfo() ? info.LinePosition : 1;
    }

    private static System.Xml.IXmlLineInfo? FindAttribute(XElement element, string attributeName)
    {
        foreach (XAttribute attribute in element.Attributes())
        {
            if (string.Equals(attribute.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase))
            {
                return attribute;
            }
        }

        return null;
    }

    internal readonly record struct XmlFinding(string RuleId, string Message, int Line, int Column);
}
