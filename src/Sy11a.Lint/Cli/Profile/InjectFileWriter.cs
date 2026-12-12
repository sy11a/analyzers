using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli.Profile;

// 0006 step 2, R-020/R-021/R-023: the two generated files profile mode writes to
// <tempRoot> before the build - sy11a.inject.props and sy11a.inject.globalconfig.
// The targets file (sy11a.inject.targets) is packed next to the assembly; profile
// mode passes it via BuildRequest.TargetsPath so the gate's already-configured
// hook (-p:CustomAfterDirectoryBuildTargets) routes through it, and adds
// -p:Sy11aInjectFile=<tempRoot>/sy11a.inject.props as the last lint switch so
// the targets file loads the generated file at evaluation time.
//
// The generated file is written from a successful ResolvePolicyAsync; a failure
// there means the package directories under <tempRoot>/policy are absent or
// untrustworthy. The writer does NOT throw on a broken manifest - it returns a
// ProfileProblem so ProfileBuild can route it through
// the error report writer as SY-MANIFEST (the same shape the
// null-policy case uses).
internal static class InjectFileWriter
{
    private const string Sy11aAnalyzersPackageId = "sy11a.analyzers";
    private const string Sy11aAnalyzersPropsFileName = "Sy11a.Analyzers.props";
    private const string Sy11aAnalyzersTargetsFileName = "Sy11a.Analyzers.targets";
    private const string Sy11aAnalyzersGlobalConfigFileName = "Sy11a.Analyzers.globalconfig";
    private const string Sy11aAnalyzersTestProjectsGlobalConfigFileName = "Sy11a.Analyzers.TestProjects.globalconfig";
    private const string WorkspaceBannedSymbolsFileName = "BannedSymbols.txt";

    // The fixed name of the inject's own globalconfig file (0006 R-060). One
    // source of truth: this constant and InjectFileWriter.Write both build the
    // path the same way; trust inputs (InjectPolicy.InjectGlobalConfigPath) read
    // it from the WriteResult so ConfigFileScanner and InjectFileWriter cannot
    // drift apart. Per case 0006 step 2.
    internal const string InjectGlobalConfigFileName = "sy11a.inject.globalconfig";

    // The demoted-copies directory profile mode writes inside <tempRoot>. Holds
    // the two globalconfig copies whose `error` lines have been demoted to
    // `warning` so a finding in an unchanged file of a referenced project does
    // not fail csc (case 0006 step 2, ruling 2026-10-17 "findings never stop
    // the build"). The injector trust-recognition consults the real path +
    // recorded hash, never the directory; the demoted copies are never under
    // <tempRoot>/policy/ and are never written into the repository.
    internal const string DemotedConfigDirectoryName = "demoted";

    // The house-rules directory profile mode writes the workspace
    // BannedSymbols.txt copy inside (case 0006 step 7 R-070). Sits next to
    // <DemotedConfigDirectoryName/>, NOT under <tempRoot>/policy/ - the
    // verified-packages directory must hold only the verified package copies
    // (PackageLocation.IsTrustedPackageDir) so a generated file sitting
    // beside them is never confused for a verified package file. The
    // injector trust-recognition for this copy (InjectPolicy.GetObservedHash
    // in BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy) consults the recorded
    // path + hash, never the directory; the directory name is a constant so
    // the writer, the policy, and the build transcript agree on one path.
    internal const string HouseRulesDirectoryName = "house-rules";

    // The result of writing all the generated files: the props path the build
    // gets via -p:Sy11aInjectFile=, the globalconfig path the gate exempts
    // itself from (R-060), the SHA-256 (hex) of the globalconfig's exact bytes
    // (maintainer 2026-10-17, plan-step2 Decisions; ConfigFileScanner compares
    // it against the on-disk bytes at scan time), the demoted-copy path +
    // hash for the production globalconfig (so an error-level finding in an
    // unchanged file of a referenced project does not break csc - ruling 2026-
    // 10-17, "findings never stop the build"), and the same for the test-
    // projects globalconfig (so the same exemption covers test projects without
    // adding it to projects that do not get the file), or a ProfileProblem to
    // surface as SY-MANIFEST. The four new fields keep the existing two-field
    // callers (the existing tests) compiling without a change: the writer's
    // ReadResult record grows but every assignment uses named arguments.
    //
    // Step 7 R-070: BannedSymbolsCopyPath/Hash are the path and SHA-256 of
    // the <tempRoot>/house-rules/BannedSymbols.txt copy the writer placed
    // next to the demoted copies (and NOT under <tempRoot>/policy/, which
    // holds only the verified package copies - PackageLocation's
    // IsTrustedPackageDir is the gate). Both are null when the workspace
    // has no BannedSymbols.txt (a missing file means no house rules; the
    // build does not get an AdditionalFiles entry and the trust map stays
    // empty). A failed WriteResult (Problem is not null) means the
    // workspace file failed R-070 validation (SY-WORKSPACE), and the rest
    // of the fields are null - the writer wrote nothing to disk, like the
    // manifest-failure case.
    internal readonly record struct WriteResult(
        string? PropsPath,
        string? GlobalConfigPath,
        string? GlobalConfigHash,
        ProfileProblem? Problem,
        string? DemotedMainConfigPath = null,
        string? DemotedMainConfigHash = null,
        string? DemotedTestProjectsConfigPath = null,
        string? DemotedTestProjectsConfigHash = null,
        string? BannedSymbolsCopyPath = null,
        string? BannedSymbolsCopyHash = null,
        string? PropsHash = null)
    {
        public bool Failed => Problem is not null;
    }

    // Writes both generated files under <tempRoot>. On success the props path
    // is the value -p:Sy11aInjectFile= receives; on a broken sy11a.analyzers
    // manifest the writer returns a SY-MANIFEST ProfileProblem and writes
    // nothing to disk. The third argument is the operator's workspace root
    // (<ws>) - R-070: the house BannedSymbols.txt is read from this path, not
    // from the gated repository, validated, and copied next to the other
    // generated inject files. The build then loads the COPY (whose bytes
    // match what the gate validated) instead of reading the workspace file in
    // place; this closes the gap where a build between the snapshot and the
    // scan could swap the workspace file for one the gate never checked.
    public static WriteResult Write(string tempRoot, PolicyResolution resolution, string workspaceFullPath)
    {
        ArgumentNullException.ThrowIfNull(tempRoot);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(workspaceFullPath);

        ResolvedPackage? sysPackage = ResolveSy11aAnalyzers(resolution);
        if (sysPackage is null)
        {
            return SyManifestFailure("sy11a.analyzers not in the resolved policy closure; the inject cannot run");
        }

        string? propsPath = FindBuildTransitiveFile(sysPackage, Sy11aAnalyzersPropsFileName);
        string? targetsPath = FindBuildTransitiveFile(sysPackage, Sy11aAnalyzersTargetsFileName);
        string? policyGlobalConfigPath = FindBuildTransitiveFile(sysPackage, Sy11aAnalyzersGlobalConfigFileName);
        string? policyTestProjectsConfigPath = FindBuildTransitiveFile(sysPackage, Sy11aAnalyzersTestProjectsGlobalConfigFileName);
        if (propsPath is null || targetsPath is null || policyGlobalConfigPath is null || policyTestProjectsConfigPath is null)
        {
            return SyManifestFailure(
                $"{Sy11aAnalyzersPackageId}: required buildTransitive entries '{Sy11aAnalyzersPropsFileName}', '{Sy11aAnalyzersTargetsFileName}', '{Sy11aAnalyzersGlobalConfigFileName}' and '{Sy11aAnalyzersTestProjectsGlobalConfigFileName}' not found in the resolved package; the inject cannot run");
        }

        // Step 7 R-070: validate the workspace's BannedSymbols.txt BEFORE
        // writing any file to <tempRoot>. A bad line is a SY-WORKSPACE error
        // (case 0006 step 7 plan point 12, "A line without a message is a
        // workspace error (exit 2, naming the line)"): the writer returns
        // nothing to disk, like the manifest-failure case above. The
        // returned path and hash fields stay null on failure, the demoted
        // copies and the globalconfig are not written, and the run ends
        // before the build starts.
        if (!TryCopyWorkspaceBannedSymbols(tempRoot, workspaceFullPath,
                out string? bannedSymbolsCopyPath, out string? bannedSymbolsCopyHash, out ProfileProblem? bannedProblem))
        {
            return new WriteResult(PropsPath: null, GlobalConfigPath: null, GlobalConfigHash: null, Problem: bannedProblem);
        }

        CreateProfileDirectory(tempRoot);
        string propsFilePath = Path.Combine(tempRoot, "sy11a.inject.props");
        string globalConfigPath = Path.Combine(tempRoot, InjectGlobalConfigFileName);

        string globalConfigHash = WriteGlobalConfig(globalConfigPath);

        DemotedConfigSet demoted = WriteDemotedConfigSet(tempRoot, policyGlobalConfigPath, policyTestProjectsConfigPath);

        string propsHash = WritePropsFile(propsFilePath, resolution, globalConfigPath, demoted.MainPath, demoted.TestProjectsPath,
            bannedSymbolsCopyPath, propsPath, targetsPath);
        return new WriteResult(
            PropsPath: propsFilePath,
            GlobalConfigPath: globalConfigPath,
            GlobalConfigHash: globalConfigHash,
            Problem: null,
            DemotedMainConfigPath: demoted.MainPath,
            DemotedMainConfigHash: demoted.MainHash,
            DemotedTestProjectsConfigPath: demoted.TestProjectsPath,
            DemotedTestProjectsConfigHash: demoted.TestProjectsHash,
            BannedSymbolsCopyPath: bannedSymbolsCopyPath,
            BannedSymbolsCopyHash: bannedSymbolsCopyHash,
            PropsHash: propsHash);
    }

    // The SY-MANIFEST failure case: every required path field null, the
    // ProfileProblem carries the human-readable reason. Both pre-existing
    // early-return cases call this so the record literal lives in one
    // place and Write stays readable.
    private static WriteResult SyManifestFailure(string message)
    {
        return new WriteResult(
            PropsPath: null,
            GlobalConfigPath: null,
            GlobalConfigHash: null,
            Problem: new ProfileProblem("SY-MANIFEST", message));
    }

    // <tempRoot>/profile/ is created unconditionally so the sandbox can
    // bind it read-only and a build cannot create an overlay there (an
    // unnamed profile leaves it empty). Idempotent: the profile overlay
    // writer that later creates the same directory is unaffected.
    private static void CreateProfileDirectory(string tempRoot) =>
        _ = Directory.CreateDirectory(Path.Combine(tempRoot, "profile"));

    // The two demoted-config copies grouped so the call site can pass each
    // path / hash to WritePropsFile and to the WriteResult positional record.
    // Extracted from Write so the orchestrator method stays under the
    // MA0051 60-line cap.
    private readonly record struct DemotedConfigSet(
        string MainPath,
        string MainHash,
        string TestProjectsPath,
        string TestProjectsHash);

    // The demoted copies (ruling 2026-10-17, "findings never stop the
    // build"): one per required globalconfig, same file name, byte-for-
    // byte the original with `<key>.severity = error` lines rewritten to
    // `<key>.severity = warning` (CS ids are the exception - left
    // untouched). They live under <tempRoot>/<DemotedConfigDirectoryName>/
    // so the bypass scan's trust path+hash gate keeps them apart from any
    // file the repository or the build drops there; they are never under
    // <tempRoot>/policy/ (the verified copy's parent) and never in the
    // repository tree. The injector targets substitute them in for the
    // matching same-named item of EditorConfigFiles at CoreCompile. The
    // workspace BannedSymbols.txt copy follows the same trust shape: a
    // real-path + recorded-hash gate, written under its own
    // <HouseRulesDirectoryName/> directory next to this one (and never
    // under <tempRoot>/policy/ - PackageLocation's <tempRoot>/policy/
    // trust only accepts the verified package copies), with
    // BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy re-reading the bytes.
    private static DemotedConfigSet WriteDemotedConfigSet(
        string tempRoot,
        string policyGlobalConfigPath,
        string policyTestProjectsConfigPath)
    {
        string demotedRoot = Path.Combine(tempRoot, DemotedConfigDirectoryName);
        _ = Directory.CreateDirectory(demotedRoot);
        string mainPath = Path.Combine(demotedRoot, Sy11aAnalyzersGlobalConfigFileName);
        string mainHash = WriteDemotedGlobalConfig(policyGlobalConfigPath, mainPath);
        string testProjectsPath = Path.Combine(demotedRoot, Sy11aAnalyzersTestProjectsGlobalConfigFileName);
        string testProjectsHash = WriteDemotedGlobalConfig(policyTestProjectsConfigPath, testProjectsPath);
        return new DemotedConfigSet(mainPath, mainHash, testProjectsPath, testProjectsHash);
    }

    private static ResolvedPackage? ResolveSy11aAnalyzers(PolicyResolution resolution)
    {
        foreach (ResolvedPackage pkg in resolution.Packages)
        {
            if (string.Equals(pkg.Package.Id, Sy11aAnalyzersPackageId, StringComparison.OrdinalIgnoreCase))
            {
                return pkg;
            }
        }

        return null;
    }

    private static string? FindBuildTransitiveFile(ResolvedPackage pkg, string fileName)
    {
        foreach (string candidate in pkg.BuildTransitiveFiles)
        {
            if (string.Equals(Path.GetFileName(candidate), fileName, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return null;
    }

    // 0006 step 4 plan item 15: the path to the policy's own production
    // globalconfig inside the resolved sy11a.analyzers package. The profile
    // check (S3e next task) reads this file with PolicySeverityLookup to
    // learn each rule's policy severity, which the guard compares a profile
    // line against. null when the package is missing from the resolution or
    // has no buildTransitive copy of the file - either case is "no policy
    // to compare against", so the caller treats null as "no profile check
    // possible" rather than as a throw.
    internal static string? FindPolicyGlobalConfig(PolicyResolution resolution)
    {
        ResolvedPackage? package = ResolveSy11aAnalyzers(resolution);
        if (package is null)
        {
            return null;
        }

        return FindBuildTransitiveFile(package, Sy11aAnalyzersGlobalConfigFileName);
    }

    // R-060: the profile globalconfig with `dotnet_diagnostic.<id>.severity = none`
    // for every arch-owned id. The file's global_level = 300 sits above the
    // policy's 100 and the test-project file's 200, so its entries win. A
    // repository .editorconfig can still beat this globalconfig; the matching
    // Lint-side filter in ProfileReportBuilder.Build is the second guard.
    //
    // Returns the SHA-256 (hex, lowercase) of the exact bytes written to disk,
    // so ConfigFileScanner can verify the on-disk file has not been tampered
    // with before exempting any line (maintainer 2026-10-17, plan-step2
    // Decisions). Both sides hash the same UTF-8 bytes (File.WriteAllText writes
    // UTF-8 with no BOM).
    private static string WriteGlobalConfig(string path)
    {
        StringBuilder sb = new();
        sb.Append("# sy11a-lint profile-mode arch-owned override. Case 0006 R-060.\n");
        sb.Append("is_global = true\n");
        sb.Append("global_level = 300\n");
        foreach (string id in ProfileRuleOwnership.ArchOwnedIds)
        {
            sb.Append("dotnet_diagnostic.").Append(id).Append(".severity = none\n");
        }

        string content = sb.ToString();
        File.WriteAllText(path, content);
        return Sha256Hex(content);
    }

    // Reads a verified-original globalconfig from `sourcePath`, writes the
    // demoted form (every `... = error` line rewritten to `... = warning`,
    // CS ids unchanged) to `targetPath`, and returns the SHA-256 (hex,
    // lowercase) of the target's exact bytes for the trust/ConfigFileScanner
    // path+hash gate. Pure transform: it never touches the verified copy or
    // anything else on disk; the verified originals stay at their hashes.
    private static string WriteDemotedGlobalConfig(string sourcePath, string targetPath)
    {
        string original = File.ReadAllText(sourcePath);
        Demotion demotion = DemoteGlobalConfigText(original);
        string content = demotion.Text;
        File.WriteAllText(targetPath, content);
        return Sha256Hex(content);
    }

    // The outcome of demoting one file's text: the rewritten text and the list
    // of CS ids a non-empty demotion left at `error` (today the production
    // and test-projects configs do not set `error` on a `CS` id, so the list
    // is empty; the orchestrator case explicitly requires the field for the
    // closed shape so a future policy line is correctly accounted for).
    internal readonly record struct Demotion(string Text, IReadOnlyList<string> KeptCompilerIds);

    // Pure whole-file transform: takes a verified globalconfig's text, returns
    // the demoted text and the kept CS ids. Every line whose trimmed form
    // matches the regex `^<key>\s*=\s*error\s*(#.*)?$` with `<key>` ending in
    // `.severity` (the analyzer-bulk key `dotnet_analyzer_diagnostic.severity`,
    // its `category-X` form, any `dotnet_diagnostic.<id>.severity` line, any
    // `dotnet_naming_rule.<name>.severity` line - exact key shapes per ruling
    // 2026-10-17 item 1) becomes `<key> = warning` instead, with the
    // surrounding whitespace copied as the original wrote it (so the line
    // still parses the same way for Roslyn). Lines that don't match are
    // copied byte-for-byte: comments, other property keys, blank lines, and
    // section headers pass through unchanged. CS ids (`dotnet_diagnostic.CS<digits>`)
    // are the exception: their `error` lines are not demoted, and the CS id
    // is appended to `KeptCompilerIds`. Any read failure here surfaces as an
    // exception the caller catches; the writer here is a small enough surface
    // that no extra try/catch is justified.
    internal static Demotion DemoteGlobalConfigText(string text)
    {
        List<(string Line, string Terminator)> lines = [.. SplitKeepingEmpty(text)];
        List<string> keptIds = [];
        StringBuilder sb = new();
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i].Line;
            string terminator = lines[i].Terminator;
            LineTransform outcome = DemoteSeverityLine(line);
            if (outcome.KeptCsId is not null)
            {
                keptIds.Add(outcome.KeptCsId);
            }
            _ = sb.Append(outcome.Text);
            _ = sb.Append(terminator);
        }

        return new Demotion(sb.ToString(), keptIds);
    }

    // One input line, one output line, plus the CS id the line kept (if any).
    // Pure: callers run unit tests through this entry point. The regex
    // (`^<key>\s*=\s*error\b` followed by an optional trailing comment) is
    // built once per call, but the surface is so small that the cost is
    // irrelevant next to the file write.
    internal readonly record struct LineTransform(string Text, string? KeptCsId);

    // Single-line transform: returns the input line verbatim unless it is a
    // `<key>.severity = error` line for a key the demotion rule covers, in
    // which case the value is rewritten to `warning` (CS ids are kept - the
    // CS id is returned in `KeptCsId` so the caller can build the list). The
    // key shape check is the same property-name grammar Roslyn's
    // AnalyzerConfigParser accepts: `[\w\.\-_]+`, here used as a prefix-test
    // to keep the gating narrow. A `.severity = error` line whose `<key>`
    // does not start with one of the four prefixes (`dotnet_analyzer_diagnostic`,
    // `dotnet_diagnostic.`, `dotnet_naming_rule.`, `dotnet_analyzer_diagnostic.category-`)
    // passes through untouched - rule item 1.
    internal static LineTransform DemoteSeverityLine(string line)
    {
        int first = IndexOfFirstNonBlank(line);
        if (first < 0 || line[first] is '#' or ';')
        {
            return PassThrough(line);
        }

        int equalsAt = line.IndexOf('=', first, StringComparison.Ordinal);
        if (equalsAt < 0)
        {
            return PassThrough(line);
        }

        string rawKey = line[first..equalsAt].TrimEnd();
        if (!rawKey.EndsWith(".severity", StringComparison.OrdinalIgnoreCase))
        {
            return PassThrough(line);
        }

        if (!IsDemoteCovered(rawKey))
        {
            return PassThrough(line);
        }

        if (!TrySplitValue(line, equalsAt, out string head, out string value, out string tail))
        {
            return PassThrough(line);
        }

        if (!TryTrimValue(value, out string trimmed, out string valueBefore, out string valueAfter))
        {
            return PassThrough(line);
        }

        if (!string.Equals(trimmed, "error", StringComparison.OrdinalIgnoreCase))
        {
            return PassThrough(line);
        }

        if (TryMatchCsId(rawKey, out string? csId))
        {
            return new LineTransform(Text: line, KeptCsId: csId);
        }

        string demoted = head + valueBefore + "warning" + valueAfter + tail;
        return new LineTransform(Text: demoted, KeptCsId: null);
    }

    private static LineTransform PassThrough(string line) => new(Text: line, KeptCsId: null);

    private static bool TrySplitValue(string line, int equalsAt, out string head, out string value, out string tail)
    {
        int valueStart = equalsAt + 1;
        int valueEnd = line.Length;
        for (int i = valueStart; i < line.Length; i++)
        {
            char c = line[i];
            if (c is '#' or ';')
            {
                valueEnd = i;
                break;
            }
        }

        head = line[..valueStart];
        value = line[valueStart..valueEnd];
        tail = line[valueEnd..];
        return true;
    }

    private static bool TryTrimValue(string value, out string trimmed, out string valueBefore, out string valueAfter)
    {
        int valueFirst = IndexOfFirstNonBlank(value);
        if (valueFirst < 0)
        {
            trimmed = string.Empty;
            valueBefore = string.Empty;
            valueAfter = string.Empty;
            return false;
        }

        int valueLast = value.Length;
        for (int i = value.Length - 1; i >= 0; i--)
        {
            if (!char.IsWhiteSpace(value[i]))
            {
                valueLast = i + 1;
                break;
            }
        }

        trimmed = value[valueFirst..valueLast];
        valueBefore = value[..valueFirst];
        valueAfter = value[valueLast..];
        return true;
    }

    private static bool IsDemoteCovered(string key)
    {
        if (key.StartsWith("dotnet_diagnostic.", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("dotnet_naming_rule.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!key.StartsWith("dotnet_analyzer_diagnostic", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        const string SeveritySuffix = ".severity";
        string withoutSeverity = key[..^SeveritySuffix.Length];
        string middle = withoutSeverity["dotnet_analyzer_diagnostic".Length..];
        return middle.Length is 0
            || (middle.StartsWith(".category-", StringComparison.OrdinalIgnoreCase)
                && middle.Length > ".category-".Length);
    }

    private static bool TryMatchCsId(string key, out string? id)
    {
        id = null;
        const string Prefix = "dotnet_diagnostic.";
        if (!key.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string rest = key[Prefix.Length..];
        int sep = rest.IndexOf('.', StringComparison.Ordinal);
        string leaf = sep < 0 ? rest : rest[..sep];
        if (leaf.Length < 3 || leaf[0] is not 'C' || leaf[1] is not 'S')
        {
            return false;
        }

        for (int i = 2; i < leaf.Length; i++)
        {
            if (!char.IsDigit(leaf[i]))
            {
                return false;
            }
        }

        id = "CS" + leaf[2..];
        return id.Length > 2;
    }

    private static IEnumerable<(string Line, string Terminator)> SplitKeepingEmpty(string text)
    {
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n')
            {
                yield return (text[start..i].TrimEnd('\r'), "\n");
                start = i + 1;
            }
            else if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                yield return (text[start..i].TrimEnd('\r'), "\r\n");
                start = i + 2;
                i++;
            }
        }

        if (start < text.Length)
        {
            yield return (text[start..].TrimEnd('\r'), string.Empty);
        }
        else if (text.Length > 0 && (text[^1] == '\n' || text[^1] == '\r'))
        {
            yield return (string.Empty, string.Empty);
        }
    }

    private static int IndexOfFirstNonBlank(string s) => ConfigFileScanner.IndexOfFirstNonBlank(s);

    internal static string Sha256Hex(string content) => Sha256Hex(Encoding.UTF8.GetBytes(content));

    // The one lower-case hex SHA-256 of a byte span: the overlay writer, the
    // demoted copies and the closure restore all hash the bytes that landed
    // on disk through it.
    internal static string Sha256Hex(ReadOnlySpan<byte> bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    // Returns the SHA-256 of the bytes written (#1369: the build imports the
    // props, so GateFilesCheck compares them before it), the same UTF-8 hash
    // WriteGlobalConfig records.
    private static string WritePropsFile(
        string path,
        PolicyResolution resolution,
        string globalConfigPath,
        string demotedMainConfigPath,
        string demotedTestProjectsConfigPath,
        string? bannedSymbolsCopyPath,
        string propsPath,
        string targetsPath)
    {
        StringBuilder sb = new();
        sb.Append("<Project>\n\n");

        sb.Append("  <!-- Case 0006 step 2, R-020/R-023: the inject's generated props. ")
            .Append("Imported by sy11a.inject.targets at evaluation time via -p:Sy11aInjectFile=. ")
            .Append("Paths below are MSBuild-escaped before XML-escaping. -->\n");

        AppendPropertyGroup(sb, propsPath, targetsPath, globalConfigPath, demotedMainConfigPath, demotedTestProjectsConfigPath, bannedSymbolsCopyPath);

        // R-050a / R-052: expose the profile-mode signal to the compiler so
        // the analyzer reads it as `build_property.Sy11aProfileMode`.
        sb.Append("  <ItemGroup>\n");
        sb.Append("    <CompilerVisibleProperty Include=\"Sy11aProfileMode\" />\n");
        sb.Append("  </ItemGroup>\n\n");

        AppendSelectionTarget(sb, resolution);

        sb.Append("</Project>\n");
        string content = sb.ToString();
        File.WriteAllText(path, content);
        return Sha256Hex(content);
    }

    // The `<PropertyGroup>` the generated props exposes. Six properties:
    // the three path properties the targets file reads, the profile-mode
    // signal (R-050a / R-052), the demoted copy of the production
    // globalconfig (round 11 ruling 2026-10-17), the demoted copy of the
    // TestProjects globalconfig, and the house-rules copy of the workspace
    // BannedSymbols.txt when the workspace has one. The long comment blocks explain the demote and the
    // TestProjects gating; extracted so the calling method stays under
    // the 60-line MA0051 limit.
    private static void AppendPropertyGroup(
        StringBuilder sb,
        string propsPath,
        string targetsPath,
        string globalConfigPath,
        string demotedMainConfigPath,
        string demotedTestProjectsConfigPath,
        string? bannedSymbolsCopyPath)
    {
        sb.Append("  <PropertyGroup>\n");
        sb.Append("    <Sy11aInjectPolicyProps>").Append(EscapeForXml(propsPath)).Append("</Sy11aInjectPolicyProps>\n");
        sb.Append("    <Sy11aInjectPolicyTargets>").Append(EscapeForXml(targetsPath)).Append("</Sy11aInjectPolicyTargets>\n");
        sb.Append("    <Sy11aInjectGlobalConfig>").Append(EscapeForXml(globalConfigPath)).Append("</Sy11aInjectGlobalConfig>\n");
        // Case 0006 R-050a / R-052 (last paragraph): the analyzer reads
        // `build_property.Sy11aProfileMode` from the global analyzer config
        // options; anything other than `true` (case-insensitive) is normal
        // mode. The property is set here AND exposed to the compiler via
        // `<CompilerVisibleProperty Include="Sy11aProfileMode" />` below so
        // csc reads it from the build properties (the same path the
        // `build_property.IsTestProject` and `build_property.IsTestingPlatformApplication`
        // checks use elsewhere in the package). Profile mode only — this
        // whole file is profile mode's inject, so the signal is always on.
        sb.Append("    <Sy11aProfileMode>true</Sy11aProfileMode>\n");
        // 0006 step 2 round 11 (ruling 2026-10-17, "findings never stop the
        // build"): the production globalconfig's DEMOTED copy (every
        // `<key>.severity = error` rewritten to `<key>.severity = warning`, CS
        // ids left as is). The SDK folds the GlobalAnalyzerConfigFiles item
        // sy11a.analyzers.props adds for the verified original into
        // EditorConfigFiles at evaluation time, BEFORE the inject's late import,
        // so the verified original never reaches Csc when the consumer also
        // references the package from the NuGet cache. _Sy11aInjectFinal in
        // sy11a.inject.targets removes every EditorConfigFiles item whose
        // filename is Sy11a.Analyzers.globalconfig (case-insensitive) and
        // re-includes this demoted path in its place. Without the demote, a
        // `dotnet_diagnostic.<id>.severity = error` line in the verified copy
        // would make csc fail on an unchanged file of a referenced project,
        // and the dependent would never compile (SY-NOTBUILT, exit 2).
        sb.Append("    <Sy11aInjectPolicyGlobalConfig>").Append(EscapeForXml(demotedMainConfigPath)).Append("</Sy11aInjectPolicyGlobalConfig>\n");
        // The TestProjects globalconfig is added by the policy target
        // Sy11aAddTestProjectsGlobalConfig (BeforeCompile;CoreCompile); it
        // reached EditorConfigFiles only for projects the policy classifies
        // as test projects (or test support, via Sy11aTestTier non-empty).
        // The inject mirrors that constraint: _Sy11aInjectFinal only adds
        // the demoted copy when an item of that name is already in
        // EditorConfigFiles. The path here is the demoted copy; the verified
        // original is never substituted in directly.
        sb.Append("    <Sy11aInjectPolicyTestProjectsGlobalConfig>").Append(EscapeForXml(demotedTestProjectsConfigPath)).Append("</Sy11aInjectPolicyTestProjectsGlobalConfig>\n");

        // Step 7 R-070: the workspace's BannedSymbols.txt is copied to
        // <tempRoot>/house-rules/BannedSymbols.txt and validated before the
        // build; the build loads the COPY, not the workspace file in place.
        // The property's value is the copy's path, never the workspace file
        // (R-004: nothing of the inject's is committed; R-070 + R-023 trust:
        // the copy's bytes are what the gate hash-verified).
        if (bannedSymbolsCopyPath is not null)
        {
            sb.Append("    <Sy11aInjectBannedSymbols>").Append(EscapeForXml(bannedSymbolsCopyPath)).Append("</Sy11aInjectBannedSymbols>\n");
        }

        sb.Append("  </PropertyGroup>\n\n");
    }

    // Step 7 R-070: read <ws>/BannedSymbols.txt once (the file name
    // BannedApiAnalyzers matches AdditionalFiles by), validate the bytes
    // through BannedSymbolsFileValidator, and write the SAME bytes to
    // <tempRoot>/<HouseRulesDirectoryName>/BannedSymbols.txt. The copy sits
    // in its OWN directory, NOT under <tempRoot>/policy/ (the verified
    // package copies' parent) and NOT inside the <demoted>/ tree, so the
    // trust checks that gate those paths (PackageLocation.IsTrustedPackageDir,
    // IsInjectTrustedDemotedConfig via VerifiedDemotedConfigPaths) cannot
    // confuse this generated file for a verified package file or a demoted
    // copy. The house-rules directory has no special Unix mode; the copy
    // itself is made read-only on Unix (issue #478), see
    // WriteReadOnlyHouseRulesCopy for what that does and does not stop. The
    // trust in the bytes comes from the SHA-256 the scan-time check records. The SHA-256
    // (lowercase hex) of the bytes is recorded so the scan-time check
    // (InjectPolicy.GetObservedHash, same mechanism the demoted copies
    // use) can re-read the on-disk copy and refuse a build that swaps it.
    // A missing workspace file means no house rules: the props file does
    // not carry Sy11aInjectBannedSymbols, no AdditionalFiles entry reaches
    // the build, and the trust map stays empty. Returns true on success
    // (with or without a workspace file); on a validation failure returns
    // false with a SY-WORKSPACE ProfileProblem that names the file, the
    // line and the reason (the caller routes it through WriteErrorReport,
    // exit 2).
    private static bool TryCopyWorkspaceBannedSymbols(
        string tempRoot,
        string workspaceFullPath,
        out string? copyPath,
        out string? copyHash,
        out ProfileProblem? problem)
    {
        copyPath = null;
        copyHash = null;
        problem = null;

        string workspacePath = Path.Combine(workspaceFullPath, WorkspaceBannedSymbolsFileName);
        if (!File.Exists(workspacePath))
        {
            return true;
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(workspacePath);
        }
        catch (IOException ex)
        {
            problem = new ProfileProblem("SY-WORKSPACE",
                $"BannedSymbols.txt: could not read workspace file '{workspacePath}': {ex.Message}");
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            problem = new ProfileProblem("SY-WORKSPACE",
                $"BannedSymbols.txt: could not read workspace file '{workspacePath}': {ex.Message}");
            return false;
        }

        if (!BannedSymbolsFileValidator.TryValidate(bytes, out BannedSymbolsFileValidator.Problem? validationProblem))
        {
            BannedSymbolsFileValidator.Problem detail = validationProblem!.Value;
            string message = string.Format(CultureInfo.InvariantCulture,
                "{0} line {1}: {2}",
                WorkspaceBannedSymbolsFileName, detail.LineNumber, detail.Reason);
            problem = new ProfileProblem("SY-WORKSPACE", message);
            return false;
        }

        // The house-rules directory is created here on demand so this method
        // works even when no earlier run step has touched <tempRoot>; this
        // matches the demoted-copies directory's own self-contained
        // CreateDirectory at WriteDemotedConfigSet. The directory is sibling
        // to policy/ and demoted/, has no special Unix mode, and is
        // exclusive to the writer's output (no step imports or symlinks
        // it). The COPY itself is made read-only on Unix (issue #478; see
        // WriteReadOnlyHouseRulesCopy).
        string target = WriteReadOnlyHouseRulesCopy(tempRoot, bytes);

        copyPath = target;
        copyHash = Sha256Hex(bytes);
        return true;
    }

    // Writes the validated workspace BannedSymbols.txt bytes to the
    // <tempRoot>/house-rules/ copy and, on Unix, marks the copy read-only
    // for everyone (issue #478). The 0444 mode stops an in-place write only.
    // It does not stop a replace: MSBuild 18.12 (SDK 11) WriteLinesToFile
    // writes a temp file and renames it over the target, and the directory
    // stays writable (#1319). Inside the build sandbox the read-only bind
    // refuses that rename (MSB3491). Outside it, BannedSymbolsCopyCheck
    // checks the copy after the build, each failure SY-TRUST: the scan-time
    // SHA-256 (both modes), the compile-time hash (dotnet mode) and the
    // write bits (msbuild mode). The swap-and-restore residual stays: a
    // same-user process that puts the validated bytes (and in msbuild mode
    // the 0444 mode) back before the scan passes; see the
    // BannedSymbolsCopyCheck header. An existing copy is deleted first so a
    // second write in the same run does not fail on a read-only file; the
    // directory is created on demand. Returns the absolute path of the copy.
    private static string WriteReadOnlyHouseRulesCopy(string tempRoot, byte[] bytes)
    {
        string houseRulesDir = Path.Combine(tempRoot, HouseRulesDirectoryName);
        _ = Directory.CreateDirectory(houseRulesDir);
        string target = Path.Combine(houseRulesDir, WorkspaceBannedSymbolsFileName);
        if (File.Exists(target))
        {
            File.Delete(target);
        }
        File.WriteAllBytes(target, bytes);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(target,
                UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
        return target;
    }

    // Per package, classify each analyzer DLL by its package-relative path and
    // record the dll's absolute path along with the classification. The
    // selection target below consumes this table: a per-version ItemGroup
    // emits the highest-qualifying version (descending), the unversioned set
    // emits nothing when a versioned folder qualifies. No <Choose> is used;
    // MSBuild does not allow <Choose> inside <Target>.
    private static void AppendSelectionTarget(StringBuilder sb, PolicyResolution resolution)
    {
        sb.Append("  <!-- Per package: classify every analyzer DLL into one of the four folder ")
            .Append("kinds (UnversionedLegacyCs / UnversionedDotnetCs / RoslynVersioned). ")
            .Append("Selection runs at execution time so the actual compiler version the SDK ")
            .Append("picked is the constraint: $(_Sy11aInjectApi) is $(CompilerApiVersion) with ")
            .Append("the `roslyn` prefix stripped. $(_Sy11aInjectApi) is set INSIDE the target ")
            .Append("below (as its first element) so it reads $(CompilerApiVersion) at execution ")
            .Append("time: the SDK fills $(CompilerApiVersion) in _ResolveCompilerVersion ")
            .Append("(Microsoft.PackageDependencyResolution.targets) when the Roslyn targets did ")
            .Append("not set it, and that target runs before CoreCompile (after which this target ")
            .Append("runs) but after evaluation has finished. Roslyn versions are compared as ")
            .Append("System.Version via $[MSBuild]::VersionGreaterThanOrEquals. Empty ")
            .Append("$(_Sy11aInjectApi) or no qualifying versioned folder: the unversioned set ")
            .Append("wins (or contributes nothing if the package has none). -->\n");

        sb.Append("  <Target Name=\"_Sy11aInjectSelectAnalyzers\"\n");
        sb.Append("          BeforeTargets=\"CoreCompile\"\n");
        sb.Append("          Condition=\"'$(Language)' == 'C#'\">\n");
        sb.Append("    <PropertyGroup>\n");
        sb.Append("      <_Sy11aInjectApi>$(CompilerApiVersion.Replace('roslyn', ''))</_Sy11aInjectApi>\n");
        sb.Append("    </PropertyGroup>\n");

        foreach (ResolvedPackage pkg in resolution.Packages)
        {
            EmitPackageTargetBody(sb, pkg);
        }

        sb.Append("    <ItemGroup>\n");
        sb.Append("      <Sy11aInjectSelectedAnalyzers Include=\"@(_Sy11aInjectSelected)\" />\n");
        sb.Append("    </ItemGroup>\n");
        sb.Append("  </Target>\n\n");
    }

    private sealed record ClassifiedDll(string AbsolutePath, FolderKind Kind, string Version);

    // Emit per-package conditions and the matching ItemGroups. The structure:
    //   - one <PropertyGroup Condition="..."> per RoslynVersioned entry with
    //     GE(api, vk) And !GE(api, v1) ... !GE(api, v(k-1)) (the "highest
    //     qualifying version" rule, descending as System.Version).
    //   - one <ItemGroup> with the matching DLLs; each item carries a
    //     Sy11aInjectName metadata (<FileName><Extension>) so the
    //     MatchOnMetadata remove in sy11a.inject.targets can find the
    //     consumer-shipped Analyzer item by file name.
    //   - the unversioned items get the otherwise condition: empty CompilerApiVersion
    //     OR no versioned folder qualifies.
    // The conditions are produced from a pure C# classifier so the folder set
    // and version sort are unit-testable without MSBuild.
    private static void EmitPackageTargetBody(StringBuilder sb, ResolvedPackage pkg)
    {
        PackageClassifiedSets sets = ClassifyPackageDlls(pkg);
        if (sets.Versioned is { Count: 0 } && sets.Unversioned is { Count: 0 })
        {
            return;
        }

        EmitVersionedItemGroups(sb, sets);
        EmitUnversionedItemGroup(sb, sets);
    }

    // Per-package pure C# classification: walk AnalyzerDlls, classify each
    // by its package-relative path, and split into RoslynVersioned and the
    // unversioned sets. When the package ships both `analyzers/dotnet/**`
    // and `analyzers/cs/**` unversioned DLLs, keep only the dotnet ones
    // (NuGet prefers `analyzers/dotnet`).
    private static PackageClassifiedSets ClassifyPackageDlls(ResolvedPackage pkg)
    {
        List<ClassifiedDll> classified = [];
        foreach (string absoluteDll in pkg.AnalyzerDlls)
        {
            string relativeDll = Path.GetRelativePath(pkg.PackageDirectory, absoluteDll).Replace('\\', '/');
            FolderKind kind = ClassifyFolderSet(relativeDll);
            if (kind is FolderKind.NotCSharp)
            {
                continue;
            }

            string version = kind is FolderKind.RoslynVersioned ? ParseRoslynVersion(relativeDll) : string.Empty;
            classified.Add(new ClassifiedDll(absoluteDll, kind, version));
        }

        List<ClassifiedDll> versioned = [.. classified.Where(c => c.Kind is FolderKind.RoslynVersioned)];
        List<ClassifiedDll> unversioned = [.. classified.Where(c => c.Kind is not FolderKind.RoslynVersioned)];

        bool hasDotnetUnversioned = unversioned.Exists(c => c.Kind is FolderKind.UnversionedDotnetCs);
        if (hasDotnetUnversioned)
        {
            unversioned = [.. unversioned.Where(c => c.Kind is FolderKind.UnversionedDotnetCs)];
        }

        List<Version> sortedVersions = [.. versioned
            .Select(c => Version.TryParse(c.Version, out Version? v) ? v : null)
            .Where(v => v is not null)
            .Select(v => v!)
            .Distinct()
            .OrderDescending(),];
        return new PackageClassifiedSets(versioned, unversioned, sortedVersions);
    }

    // Highest qualifying version: v_k is chosen when GE(api, v_k) and for
    // every higher v_i (i < k), !GE(api, v_i). sortedVersions is descending.
    private static void EmitVersionedItemGroups(StringBuilder sb, PackageClassifiedSets sets)
    {
        for (int k = 0; k < sets.SortedVersions.Count; k++)
        {
            Version vk = sets.SortedVersions[k];
            string condition = BuildHighestVersionCondition(vk, sets.SortedVersions, k);
            sb.Append("    <ItemGroup Condition=\"").Append(condition).Append("\">\n");
            foreach (ClassifiedDll c in sets.Versioned)
            {
                if (!Version.TryParse(c.Version, out Version? cv) || cv != vk)
                {
                    continue;
                }

                AppendSelectedInclude(sb, c);
            }

            sb.Append("    </ItemGroup>\n");
        }
    }

    private static string BuildHighestVersionCondition(Version vk, IReadOnlyList<Version> sortedVersions, int k)
    {
        StringBuilder cond = new("'$(Language)' == 'C#' And '$(_Sy11aInjectApi)' != ''");
        for (int i = 0; i < k; i++)
        {
            _ = cond.Append(" And !$([MSBuild]::VersionGreaterThanOrEquals('$(_Sy11aInjectApi)', '")
                .Append(sortedVersions[i].ToString())
                .Append("'))");
        }

        _ = cond.Append(" And $([MSBuild]::VersionGreaterThanOrEquals('$(_Sy11aInjectApi)', '")
            .Append(vk.ToString())
            .Append("'))");
        return cond.ToString();
    }

    // Unversioned items: pure C# classifier shapes the MSBuild condition text.
    // With NO Roslyn-versioned folders (analyzers/dotnet/cs or analyzers/cs only,
    // e.g. BannedApi, VS Threading, Sy11a.Analyzers itself) the unversioned set
    // is the only set; the compiler is always available so the condition is just
    // `'$(Language)' == 'C#'`. With versioned folders, it is selected when no
    // versioned folder qualifies (empty compiler api, OR api lower than the
    // lowest), so the unversioned set fills the gap. Round 9 fix: the previous
    // shape always ANDed `'$(_Sy11aInjectApi)' == ''`, which a known compiler
    // api always failed, so packages with no versioned set (BannedApi, VS
    // Threading, Sy11a.Analyzers) never had their DLLs selected.
    private static void EmitUnversionedItemGroup(StringBuilder sb, PackageClassifiedSets sets)
    {
        if (sets.Unversioned.Count is 0)
        {
            return;
        }

        sb.Append("    <ItemGroup Condition=\"").Append(BuildUnversionedCondition(sets.SortedVersions)).Append("\">\n");
        foreach (ClassifiedDll c in sets.Unversioned)
        {
            AppendSelectedInclude(sb, c);
        }

        sb.Append("    </ItemGroup>\n");
    }

    // The full <ItemGroup Condition="..."> for the unversioned set. Pure so the
    // two shapes can be unit-tested without MSBuild:
    //   - no versioned folders: `'$(Language)' == 'C#'`;
    //   - versioned folders present: `'$(Language)' == 'C#' And ('$(_Sy11aInjectApi)' == '' Or !GE(api, lowest))`.
    // Both lists are pinned by tests.
    internal static string BuildUnversionedCondition(IReadOnlyList<Version> sortedVersions)
    {
        if (sortedVersions.Count is 0)
        {
            return "'$(Language)' == 'C#'";
        }

        return string.Format(CultureInfo.InvariantCulture,
            "'$(Language)' == 'C#' And ('$(_Sy11aInjectApi)' == '' Or !$([MSBuild]::VersionGreaterThanOrEquals('$(_Sy11aInjectApi)', '{0}')))",
            sortedVersions[^1].ToString());
    }

    // One <_Sy11aInjectSelected Include=...> with the Sy11aInjectName
    // metadata so the MatchOnMetadata remove in sy11a.inject.targets can
    // find the matching Analyzer item by file name. The Include is a literal
    // path (not @(...)), so the item's own metadata cannot be referenced via
    // an unqualified %(...) inside a target - an unqualified %(...) there is
    // a batching reference, not self-metadata. The file name is computed in
    // C# (Path.GetFileName) and escaped with the same MSBuild + XML pass as
    // the path.
    private static void AppendSelectedInclude(StringBuilder sb, ClassifiedDll c)
    {
        sb.Append("      <_Sy11aInjectSelected Include=\"").Append(EscapeForXml(c.AbsolutePath))
            .Append("\" Sy11aInjectName=\"").Append(EscapeForXml(Path.GetFileName(c.AbsolutePath)))
            .Append("\" />\n");
    }

    private sealed record PackageClassifiedSets(
        List<ClassifiedDll> Versioned,
        List<ClassifiedDll> Unversioned,
        List<Version> SortedVersions);

    internal enum FolderKind
    {
        NotCSharp,
        UnversionedLegacyCs,
        UnversionedDotnetCs,
        RoslynVersioned,
    }

    // Pure folder classification: maps a package-relative DLL path to one of
    // the four FolderKind values. The shape matches the NuGet rule:
    //   analyzers/cs/<file>                            -> UnversionedLegacyCs
    //   analyzers/dotnet/<file>                        -> UnversionedDotnetCs
    //   analyzers/dotnet/cs/<file>                     -> UnversionedDotnetCs
    //   analyzers/dotnet/roslynX.Y/cs/<file>           -> RoslynVersioned
    //                                                       (X.Y must parse as System.Version)
    //   analyzers/dotnet/roslynX.Y/<file>              -> NotCSharp
    // VB / F# / *.resources.dll / unknown shapes / non-.dll return NotCSharp.
    internal static FolderKind ClassifyFolderSet(string packageRelativeDll)
    {
        if (string.IsNullOrEmpty(packageRelativeDll)
            || !packageRelativeDll.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || packageRelativeDll.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
        {
            return FolderKind.NotCSharp;
        }

        string[] parts = packageRelativeDll.Split('/');
        if (parts.Length < 3 || !string.Equals(parts[0], "analyzers", StringComparison.OrdinalIgnoreCase))
        {
            return FolderKind.NotCSharp;
        }

        return ClassifyAnalyzersPath(parts);
    }

    private static FolderKind ClassifyAnalyzersPath(string[] parts)
    {
        // analyzers/dotnet/<file> -> dotnet root, file directly inside
        if (parts.Length is 3 && string.Equals(parts[1], "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return FolderKind.UnversionedDotnetCs;
        }

        // analyzers/cs/<file> -> legacy unversioned
        if (parts.Length is 3 && string.Equals(parts[1], "cs", StringComparison.OrdinalIgnoreCase))
        {
            return FolderKind.UnversionedLegacyCs;
        }

        // analyzers/dotnet/cs/<file> -> dotnet unversioned
        if (parts.Length is 4
            && string.Equals(parts[1], "dotnet", StringComparison.OrdinalIgnoreCase)
            && string.Equals(parts[2], "cs", StringComparison.OrdinalIgnoreCase))
        {
            return FolderKind.UnversionedDotnetCs;
        }

        // analyzers/dotnet/roslynX.Y/cs/<file> -> Roslyn-versioned
        if (parts.Length is 5
            && string.Equals(parts[1], "dotnet", StringComparison.OrdinalIgnoreCase)
            && string.Equals(parts[3], "cs", StringComparison.OrdinalIgnoreCase)
            && parts[2].StartsWith("roslyn", StringComparison.OrdinalIgnoreCase))
        {
            string versionPart = parts[2][6..];
            return Version.TryParse(versionPart, out _)
                ? FolderKind.RoslynVersioned
                : FolderKind.NotCSharp;
        }

        return FolderKind.NotCSharp;
    }

    // Strips the `roslyn` prefix from the third folder segment of an
    // `analyzers/dotnet/roslynX.Y/cs/<file>` path and returns the "X.Y"
    // string. Returns empty for any other path. The version comparison at
    // execution time uses $[MSBuild]::VersionGreaterThanOrEquals, which
    // parses the value itself; this helper only extracts the literal.
    // Version.TryParse rejects `roslyn4.` (trailing dot), `roslyn..1` (empty
    // component), `roslyn1.2.3.4.5` (more than 4 components - Version only
    // accepts 2-4), and any other shape System.Version rejects.
    internal static string ParseRoslynVersion(string packageRelativeDll)
    {
        if (string.IsNullOrEmpty(packageRelativeDll))
        {
            return string.Empty;
        }

        string[] parts = packageRelativeDll.Split('/');
        if (parts.Length < 5
            || !string.Equals(parts[0], "analyzers", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(parts[1], "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        string folder = parts[2];
        if (!folder.StartsWith("roslyn", StringComparison.OrdinalIgnoreCase) || folder.Length is 6)
        {
            return string.Empty;
        }

        string version = folder[6..];
        return Version.TryParse(version, out _) ? version : string.Empty;
    }

    // MSBuild escaping of a string before it is written into a generated
    // props file (applied before XML escaping). MSBuild treats these six
    // characters specially when reading a property value or an Item Include;
    // a value that contains one would be parsed as an expression, a list, or
    // a glob. Items also need '*' and '?' escaped (otherwise they glob). The
    // '%' -> %25 escape is applied first so the percent signs the next
    // passes write are not re-escaped.
    internal static string EscapeForMsBuild(string value)
    {
        return value
            .Replace("%", "%25", StringComparison.Ordinal)
            .Replace("$", "%24", StringComparison.Ordinal)
            .Replace("@", "%40", StringComparison.Ordinal)
            .Replace(";", "%3B", StringComparison.Ordinal)
            .Replace("'", "%27", StringComparison.Ordinal)
            .Replace("*", "%2A", StringComparison.Ordinal)
            .Replace("?", "%3F", StringComparison.Ordinal);
    }

    // XML escaping of a string after MSBuild escaping. The MSBuild escapes
    // do not produce any XML metacharacters (they are all %XX), so the
    // XML escapes are safe to apply second.
    internal static string EscapeForXml(string value)
    {
        string msbuild = EscapeForMsBuild(value);
        return msbuild
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);
    }
}