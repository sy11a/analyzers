using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

public sealed class ConfigFileScannerTests : IDisposable
{
    private readonly TestRepo _repo = new()
    {
        Catalog = TestRepo.CatalogOf(("CA1861", "error"), ("CA1031", "error"), ("CA1707", "none")),
    };

    public void Dispose() => _repo.Dispose();

    private CheckReport Scan(string path, params string[] lines)
    {
        string file = _repo.WriteSource(path, lines);
        _ = _repo.AddScanned("App", "net10.0", p => p with { ConfigFiles = [_repo.MainConfigPath, file] });
        return _repo.Build();
    }

    [Theory]
    [InlineData("none")]
    [InlineData("silent")]
    [InlineData("suggestion")]
    [InlineData("default")]
    [InlineData("NONE")]
    [InlineData("info")]
    [InlineData("hidden")]
    [InlineData("Refactoring")]
    [InlineData("warnning")]
    [InlineData("")]
    public void LoweringASeverityOfAGatedRule_IsAFindingAtThatLine(string severity)
    {
        string line = "dotnet_diagnostic.CA1861.severity = " + severity;

        CheckReport report = Scan(".editorconfig", "root = true", "[*.cs]", line);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(line.TrimEnd() + " lowers gated rule CA1861", finding.Message);
        Assert.Equal(".editorconfig:3:1", FindingFormat.Where(finding));
        Assert.Equal(CheckStatus.Findings, report.Status);
        Assert.Equal(1, report.ExitCode);
    }

    [Theory]
    [InlineData("CS8785", ".editorconfig", "root = true", "[*.cs]")]
    [InlineData("CS8784", ".editorconfig", "root = true", "[*.cs]")]
    [InlineData("CS8785", ".globalconfig", "is_global = true", "")]
    public void LoweringTheSeverityOfAFailedGeneratorId_IsAFindingAtThatLine(string id, string path, string first, string second)
    {
        string line = $"dotnet_diagnostic.{id}.severity = none";
        string[] lines = second is "" ? [first, line] : [first, second, line];

        CheckReport report = Scan(path, lines);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal($"{line} lowers gated rule {id}", finding.Message);
        Assert.Equal($"{path}:{lines.Length}:1", FindingFormat.Where(finding));
        Assert.Equal(CheckStatus.Findings, report.Status);
    }

    [Theory]
    [InlineData("warning")]
    [InlineData("error")]
    [InlineData("Warning")]
    [InlineData("WARNING")]
    [InlineData("Error")]
    [InlineData("ERROR")]
    [InlineData("  error  ")]
    [InlineData("error # none")]
    [InlineData("warning\t;none")]
    public void RaisingASeverity_IsNotAFinding(string severity)
    {
        CheckReport report = Scan(".editorconfig", "[*.cs]", "dotnet_diagnostic.CA1861.severity = " + severity);

        Assert.Empty(report.Findings);
        Assert.Equal(CheckStatus.Clean, report.Status);
    }

    [Theory]
    [InlineData("dotnet_diagnostic.CA1861.severity : none", "dotnet_diagnostic.CA1861.severity : none")]
    [InlineData("dotnet_diagnostic.CA1861.severity:none", "dotnet_diagnostic.CA1861.severity:none")]
    [InlineData("dotnet_diagnostic.CA1861.severity = none#x", "dotnet_diagnostic.CA1861.severity = none")]
    [InlineData("dotnet_diagnostic.CA1861.severity = none ;x", "dotnet_diagnostic.CA1861.severity = none")]
    [InlineData("dotnet_diagnostic.CA1861.severity=none;x", "dotnet_diagnostic.CA1861.severity=none")]
    [InlineData("dotnet_diagnostic.CA1861.severity : silent # why", "dotnet_diagnostic.CA1861.severity : silent")]
    public void RoslynGrammar_ColonSeparatorAndCommentsWithoutSpace_AreStillTheSameFinding(string line, string text)
    {
        CheckReport report = Scan(".editorconfig", "[*.cs]", line);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal(text + " lowers gated rule CA1861", finding.Message);
        Assert.Equal(".editorconfig:2:1", FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData("dotnet_diagnostic.CA1861.severity : warning")]
    [InlineData("dotnet_diagnostic.CA1861.severity = error#none")]
    [InlineData("dotnet_diagnostic.CA1861.severity = ERROR ;none")]
    [InlineData("dotnet_diagnostic.CA1861.severity:Warning;none")]
    [InlineData("dotnet_analyzer_diagnostic.severity : error")]
    [InlineData("dotnet_analyzer_diagnostic.category-Style.severity = Warning#none")]
    [InlineData("[dotnet_diagnostic.CA1861.severity = none \\# x]")]
    [InlineData("[src/a\\#b/*.cs] # dotnet_diagnostic.CA1861.severity = none")]
    [InlineData("dotnet_analyzer_diagnostic.other.severity = none")]
    [InlineData("dotnet_diagnostic.CA1861.severity.extra = none")]
    public void RoslynGrammar_RaisedSeverityHeadersAndOtherKeys_AreNotFindings(string line) =>
        Assert.Empty(Scan(".editorconfig", "[*.cs]", line).Findings);

    [Theory]
    [InlineData("dotnet_analyzer_diagnostic.severity : info")]
    [InlineData("dotnet_analyzer_diagnostic.category-Style.severity:hidden")]
    [InlineData("dotnet_analyzer_diagnostic.category-Style.severity = refactoring")]
    [InlineData("dotnet_analyzer_diagnostic.severity = default#reset")]
    [InlineData("dotnet_analyzer_diagnostic.severity = warnin")]
    [InlineData("dotnet_analyzer_diagnostic.category-Style.severity =")]
    public void RoslynGrammar_LoweringEveryRuleWithOtherValuesAndSeparators_IsAFinding(string line)
    {
        CheckReport report = Scan(".editorconfig", "[*.cs]", line);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.EndsWith(" lowers every rule it covers", finding.Message, StringComparison.Ordinal);
        Assert.Equal(".editorconfig:2:1", FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData("generated_code:true", "generated_code:true")]
    [InlineData("GENERATED_CODE = TRUE", "GENERATED_CODE = TRUE")]
    [InlineData("generated_code = true#x", "generated_code = true")]
    [InlineData("generated_code = true ; reason", "generated_code = true")]
    public void RoslynGrammar_GeneratedCodeTrue_IsAFindingWhateverTheSpelling(string line, string text)
    {
        CheckReport report = Scan(".editorconfig", "[*.cs]", line);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-GENERATED", finding.RuleId);
        Assert.Equal(text + " hides files from the analyzers", finding.Message);
    }

    [Theory]
    [InlineData("dotnet_diagnostic.CA1861.severity = error b")]
    [InlineData("dotnet_diagnostic.CA1861.severity = none b  # error")]
    public void ValueIsTheTextBeforeTheCommentWithoutTrailingBlanks_SoAValueWithAnInnerSpaceStillLowers(string line)
    {
        CheckReport report = Scan(".editorconfig", "[*.cs]", line);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal(".editorconfig:2:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void VeryLongNearMatchingLines_AreScannedWithoutThrowing()
    {
        const string key = "dotnet_diagnostic.CA1861.severity";

        CheckReport report = Scan(
            ".editorconfig",
            "[*.cs]",
            key + " = error" + new string(' ', 100_000) + "x",
            key + new string(' ', 100_000),
            "[" + new string('a', 100_000));

        _ = Assert.Single(report.Findings);
    }

    [Fact]
    public void SectionHeaderWithAnEscapedHash_DoesNotHideTheLinesAfterIt()
    {
        CheckReport report = Scan(".editorconfig", "[src/a\\#b/*.cs]", "dotnet_diagnostic.CA1861.severity = none");

        Assert.Equal(".editorconfig:2:1", FindingFormat.Where(Assert.Single(report.Findings)));
    }

    [Theory]
    [InlineData("CA1707")]
    [InlineData("CS0618")]
    [InlineData("MA9999")]
    public void LoweringARuleThatIsNotGated_IsNotAFinding(string id)
    {
        CheckReport report = Scan(".editorconfig", "[*.cs]", $"dotnet_diagnostic.{id}.severity = none");

        Assert.Empty(report.Findings);
    }

    [Theory]
    [InlineData("# dotnet_diagnostic.CA1861.severity = none")]
    [InlineData("   ; dotnet_diagnostic.CA1861.severity = none")]
    [InlineData("dotnet_diagnostic.CA1861.severity = warning # was none")]
    [InlineData("dotnet_diagnostic.CA1861.severity = warning ; was none")]
    [InlineData("")]
    [InlineData("dotnet_diagnostic.CA1861.severity")]
    [InlineData("[dotnet_diagnostic.CA1861.severity = none]")]
    public void CommentsBlankAndHeaderLines_AreNotFindings(string line) =>
        Assert.Empty(Scan(".editorconfig", "[*.cs]", line).Findings);

    [Fact]
    public void TrailingComment_IsStrippedFromTheMessage()
    {
        CheckReport report = Scan(".editorconfig", "dotnet_diagnostic.CA1861.severity = none # reason");

        Assert.Equal("dotnet_diagnostic.CA1861.severity = none lowers gated rule CA1861", Assert.Single(report.Findings).Message);
    }

    [Fact]
    public void KeysAndValues_AreCaseInsensitiveAndTolerateSpacing()
    {
        CheckReport report = Scan(".editorconfig", "  DOTNET_DIAGNOSTIC.ca1861.SEVERITY=Silent  ");

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("DOTNET_DIAGNOSTIC.ca1861.SEVERITY=Silent lowers gated rule CA1861", finding.Message);
    }

    [Theory]
    [InlineData("dotnet_analyzer_diagnostic.severity = none")]
    [InlineData("dotnet_analyzer_diagnostic.severity = default")]
    [InlineData("dotnet_analyzer_diagnostic.category-Style.severity = silent")]
    [InlineData("dotnet_analyzer_diagnostic.category-Performance.severity = suggestion")]
    public void LoweringEveryRule_IsAFinding(string line)
    {
        CheckReport report = Scan(".editorconfig", "[*.cs]", line);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal(line + " lowers every rule it covers", finding.Message);
        Assert.Equal(".editorconfig:2:1", FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData("dotnet_analyzer_diagnostic.severity = warning")]
    [InlineData("dotnet_analyzer_diagnostic.category-Style.severity = error")]
    public void RaisingEveryRule_IsNotAFinding(string line) =>
        Assert.Empty(Scan(".editorconfig", "[*.cs]", line).Findings);

    [Fact]
    public void GeneratedCodeTrue_IsAGeneratedFinding()
    {
        CheckReport report = Scan(".editorconfig", "[*.cs]", "generated_code = true");

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-GENERATED", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal("generated_code = true hides files from the analyzers", finding.Message);
        Assert.Equal(".editorconfig:2:1", FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData("generated_code = false")]
    [InlineData("generated_code = auto")]
    [InlineData("GENERATED_CODE:Auto")]
    [InlineData("generated_code =")]
    public void GeneratedCodeWithAnyOtherValue_IsAGeneratedFindingToo(string line)
    {
        // R-038: only the package sets generated_code; `false` clashes with its section and `auto` (or an unreadable value)
        // brings Roslyn's <auto-generated> header heuristic back.
        CheckReport report = Scan(".editorconfig", "[*.cs]", line);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-GENERATED", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(line.TrimEnd() + " overrides the package's generated_code; only the package sets it (R-038)", finding.Message);
        Assert.Equal(".editorconfig:2:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void GeneratedCodeInAComment_IsNotAFinding() =>
        Assert.Empty(Scan(".editorconfig", "[*.cs]", "# generated_code = true", "; generated_code = auto").Findings);

    [Theory]
    [InlineData("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.globalconfig")]
    [InlineData("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.TestProjects.globalconfig")]
    public void PackageNamedGlobalConfigInTheRepository_IsScannedLikeAnyOther(string path)
    {
        // Changed by design: only the package at the trusted cache location (hash-checked) is skipped;
        // a file with the package's name inside the repository is a look-alike and its lowering lines count.
        CheckReport report = Scan(path,
            "is_global = true",
            "dotnet_diagnostic.CA1861.severity = none",
            "dotnet_analyzer_diagnostic.severity = none",
            "generated_code = true");

        Assert.Equal(["SY-GENERATED", "SY-SEVERITY", "SY-SEVERITY"], [.. report.Findings.Select(f => f.RuleId).Order(StringComparer.Ordinal)]);
        Assert.All(report.Findings, f => Assert.StartsWith(path + ":", FindingFormat.Where(f), StringComparison.Ordinal));
    }

    [Fact]
    public void PackageGlobalConfigAtTheTrustedLocation_IsNotScanned()
    {
        // The real package files (their own lines include `dotnet_diagnostic.*.severity = none` entries for ungated rules)
        // sit at the trusted cache location and are skipped as the package's own.
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            ConfigFiles = [_repo.MainConfigPath, Path.Combine(_repo.PackageDir, "Sy11a.Analyzers.TestProjects.globalconfig")],
        });

        Assert.Empty(_repo.Build().Findings);
    }

    // #867: the same package file recorded through a `..` spelling is not the package's own: it is reported, never exempt and never scanned.
    [Fact]
    public void PackageGlobalConfigRecordedWithADotDotSpelling_IsReportedAsNotScannedNeverExempt()
    {
        _repo.Catalog = TestRepo.CatalogOf(("CA1707", "error"));
        string testProjects = Path.Combine(_repo.PackageDir, "Sy11a.Analyzers.TestProjects.globalconfig");
        string spelled = Path.Combine(_repo.PackageDir, "sub", "..", "Sy11a.Analyzers.TestProjects.globalconfig");
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            ConfigFiles = [_repo.MainConfigPath, testProjects],
            RawConfigSpellings = new Dictionary<string, string>(StringComparer.Ordinal) { [testProjects] = spelled },
        });

        CheckReport report = _repo.Build();

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal(spelled + " is not scanned: contains a '.' or '..' segment", finding.Message);
        Assert.Equal(CheckStatus.Findings, report.Status);
    }

    // #867: Roslyn collapses `lnk/..` lexically (probed with csc: it read <dir>/x.editorconfig, not the link target's parent),
    // but the gate does not rely on that; a kept raw spelling is reported and the lexical file is not read.
    [Fact]
    public void ConfigWithAKeptRawSpelling_IsReportedAsNotScanned_AndItsLinesAreNeverRead()
    {
        string file = _repo.WriteSource("x.editorconfig", "root = true", "[*.cs]", "dotnet_diagnostic.CA1861.severity = none");
        string spelled = Path.Combine(_repo.Root, "lnk", "..", "x.editorconfig");

        CheckReport report = ScanWithSpelling(file, spelled);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(spelled + " is not scanned: contains a '.' or '..' segment", finding.Message);
        Assert.Equal("x.editorconfig:1:1", FindingFormat.Where(finding));
        Assert.DoesNotContain(report.Findings, f => f.Message.Contains("lowers", StringComparison.Ordinal));
        Assert.Equal(CheckStatus.Findings, report.Status);
        Assert.Equal(1, report.ExitCode);
    }

    [Fact]
    public void ConfigBehindARealFolderLinkWithADotDotSpelling_IsReportedAsNotScanned()
    {
        string file = _repo.WriteSource("x.editorconfig", "[*.cs]", "dotnet_diagnostic.CA1861.severity = none");
        string target = Path.Combine(_repo.Root, "real", "deep");
        _ = Directory.CreateDirectory(target);
        string link = Path.Combine(_repo.Root, "lnk");
        _ = Directory.CreateSymbolicLink(link, target);
        string spelled = link + "/../x.editorconfig";

        CheckReport report = ScanWithSpelling(file, spelled);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal(spelled + " is not scanned: contains a '.' or '..' segment", finding.Message);
    }

    [Fact]
    public void ConfigWithABackslashSpellingOnUnix_IsReportedAsNotScanned()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string file = _repo.WriteSource("x.editorconfig", "[*.cs]", "dotnet_diagnostic.CA1861.severity = none");
        string spelled = _repo.Root + "/sub\\x.editorconfig";

        CheckReport report = ScanWithSpelling(file, spelled);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal(spelled + " is not scanned: contains '\\', which is not a path separator on this platform", finding.Message);
    }

    [Fact]
    public void ConfigWithoutAKeptRawSpelling_IsScannedNormally()
    {
        string file = _repo.WriteSource("x.editorconfig", "root = true", "[*.cs]", "dotnet_diagnostic.CA1861.severity = none");
        string clean = Path.Combine(_repo.Root, "x.editorconfig");

        CheckReport report = ScanWithSpelling(file, clean);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("dotnet_diagnostic.CA1861.severity = none lowers gated rule CA1861", finding.Message);
        Assert.Equal("x.editorconfig:3:1", FindingFormat.Where(finding));
        Assert.DoesNotContain(report.Findings, f => f.Message.Contains("is not scanned", StringComparison.Ordinal));
    }

    [Fact]
    public void ConfigWithNoRawSpellingEntry_IsScannedNormally()
    {
        CheckReport report = Scan("x.editorconfig", "[*.cs]", "dotnet_diagnostic.CA1861.severity = none");

        Finding finding = Assert.Single(report.Findings);
        Assert.Contains("lowers gated rule CA1861", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfigUnderDotGitWithAKeptRawSpelling_IsReportedAsNotScanned_NotSkipped()
    {
        string file = _repo.WriteSource(".git/x.globalconfig", "is_global = true", "dotnet_diagnostic.CA1861.severity = none");
        string spelled = Path.Combine(_repo.Root, ".git", "l", "..", "x.globalconfig");

        CheckReport report = ScanWithSpelling(file, spelled);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal(spelled + " is not scanned: contains a '.' or '..' segment", finding.Message);
        Assert.Equal(CheckStatus.Findings, report.Status);
    }

    [Fact]
    public void ConfigUnderDotGitWithNoRawSpelling_IsStillSkipped()
    {
        CheckReport report = Scan(".git/x.globalconfig", "is_global = true", "dotnet_diagnostic.CA1861.severity = none");

        Assert.Empty(report.Findings);
        Assert.Equal(CheckStatus.Clean, report.Status);
    }

    [Fact]
    public void TwoProjectsWithDifferentRawSpellingsOfOneFile_GiveTwoFindingsAtTheSameLocation()
    {
        string file = _repo.WriteSource("x.editorconfig", "[*.cs]", "dotnet_diagnostic.CA1861.severity = none");
        string first = Path.Combine(_repo.Root, "a", "..", "x.editorconfig");
        string second = Path.Combine(_repo.Root, "b", "..", "x.editorconfig");
        _ = AddWithSpelling("App1", file, first);
        _ = AddWithSpelling("App2", file, second);

        CheckReport report = _repo.Build();

        Assert.Equal(2, report.Findings.Count);
        Assert.All(report.Findings, f => Assert.Equal("x.editorconfig:1:1", FindingFormat.Where(f)));
        Assert.Equal(
            [first + " is not scanned: contains a '.' or '..' segment", second + " is not scanned: contains a '.' or '..' segment"],
            [.. report.Findings.Select(f => f.Message).Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public void OneProjectListingTheSameKeptSpellingTwice_GivesOneFinding()
    {
        string file = _repo.WriteSource("x.editorconfig", "[*.cs]", "dotnet_diagnostic.CA1861.severity = none");
        string spelled = Path.Combine(_repo.Root, "a", "..", "x.editorconfig");
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            ConfigFiles = [_repo.MainConfigPath, file, file],
            RawConfigSpellings = new Dictionary<string, string>(StringComparer.Ordinal) { [file] = spelled },
        });

        _ = Assert.Single(_repo.Build().Findings);
    }

    private CompiledProject AddWithSpelling(string name, string file, string spelled)
    {
        return _repo.AddScanned(name, "net10.0", p => p with
        {
            ConfigFiles = [_repo.MainConfigPath, file],
            RawConfigSpellings = new Dictionary<string, string>(StringComparer.Ordinal) { [file] = spelled },
        });
    }

    private CheckReport ScanWithSpelling(string file, string spelled)
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            ConfigFiles = [_repo.MainConfigPath, file],
            RawConfigSpellings = new Dictionary<string, string>(StringComparer.Ordinal) { [file] = spelled },
        });
        return _repo.Build();
    }

    [Fact]
    public void PackageGlobalConfigRecordedWithItsCleanSpelling_IsThePackagesOwnFileAndNotScanned()
    {
        _repo.Catalog = TestRepo.CatalogOf(("CA1707", "error"));
        string testProjects = Path.Combine(_repo.PackageDir, "Sy11a.Analyzers.TestProjects.globalconfig");
        _ = _repo.AddScanned("App", "net10.0", p => p with { ConfigFiles = [_repo.MainConfigPath, testProjects] });

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void EditedCopyOfThePackageGlobalConfigInThePackagesRoot_IsNotTrustedAndIsScanned()
    {
        string editedDir = Path.Combine(_repo.PackagesRoot, "sy11a.analyzers", "9.9.9", "buildTransitive");
        TestRepo.InstallPackageFiles(editedDir);
        string edited = Path.Combine(editedDir, "Sy11a.Analyzers.globalconfig");
        File.AppendAllText(edited, "\ndotnet_diagnostic.CA1861.severity = none\n");
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            Properties = new Dictionary<string, string>(p.Properties, StringComparer.OrdinalIgnoreCase)
            {
                ["Sy11aAnalyzersPackageDir"] = editedDir,
            },
            ConfigFiles = [edited],
        });

        CheckReport report = _repo.Build();

        Assert.Contains(report.Findings, f => f.RuleId is "SY-SEVERITY" && f.Message.Contains("lowers gated rule CA1861", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("src/Sy11a.Analyzers/other/Sy11a.Analyzers.globalconfig")]
    [InlineData("src/Sy11a.Analyzers/buildTransitive/My.globalconfig")]
    public void SimilarlyNamedConfig_IsScanned(string path)
    {
        CheckReport report = Scan(path, "is_global = true", "dotnet_diagnostic.CA1861.severity = none");

        Assert.Equal("SY-SEVERITY", Assert.Single(report.Findings).RuleId);
    }

    [Theory]
    [InlineData("obj/Debug/net10.0/App.GeneratedMSBuildEditorConfig.editorconfig", "obj/", true, "App.csproj")]
    [InlineData("src/App/bin/.editorconfig", "src/App/bin/", false, "src/App/App.csproj")]
    public void ConfigUnderTheProjectsRecordedDirectory_IsStillScanned(string path, string directory, bool intermediate, string project)
    {
        string file = _repo.WriteSource(path, "generated_code = true", "dotnet_diagnostic.CA1861.severity = none");
        string recorded = _repo.FullPath(directory);
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            ProjectPath = _repo.FullPath(project),
            ConfigFiles = [_repo.MainConfigPath, file],
            IntermediateDirectories = intermediate ? [recorded] : [],
            OutputDirectories = intermediate ? [] : [recorded],
        });

        // Changed by design (M4 review 3 finding 6): a config the build generated is read like any other,
        // so a generated globalconfig that lowers a gated rule is SY-SEVERITY.
        CheckReport report = _repo.Build();

        Assert.Equal(["SY-GENERATED", "SY-SEVERITY"], [.. report.Findings.Select(f => f.RuleId).Order(StringComparer.Ordinal)]);
        Assert.All(report.Findings, f => Assert.StartsWith(path + ":", FindingFormat.Where(f), StringComparison.Ordinal));
    }

    // #841: on Unix "obj\App.Generated..." is one file name in the project directory, not the recorded obj/App.Generated... file.
    [Theory]
    [InlineData("obj/App.GeneratedMSBuildEditorConfig.editorconfig", false)]
    [InlineData("obj\\App.GeneratedMSBuildEditorConfig.editorconfig", true)]
    public void OnUnix_ABackslashSpellingOfTheProjectsGeneratedEditorConfig_IsNotTheProjectsOwn(string spelling, bool scanned)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string file = _repo.WriteSource(spelling, "build_property.Sy11aTestTier = small");
        string recorded = _repo.FullPath("obj/App.GeneratedMSBuildEditorConfig.editorconfig");
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            ConfigFiles = [_repo.MainConfigPath, file],
            Properties = new Dictionary<string, string>(p.Properties, StringComparer.OrdinalIgnoreCase)
            {
                ["GeneratedMSBuildEditorConfigFile"] = recorded,
            },
        });

        CheckReport report = _repo.Build();

        Assert.Equal(
            scanned,
            report.Findings.Any(f => f.Message.EndsWith("sets what the analyzers read for Sy11aTestTier; only the project's generated editorconfig may carry it", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("obj/Debug/net10.0/App.GeneratedMSBuildEditorConfig.editorconfig")]
    [InlineData("src/App/bin/.editorconfig")]
    public void ConfigUnderObjOrBinThatTheProjectDidNotRecord_IsScanned(string path)
    {
        CheckReport report = Scan(path, "generated_code = true", "dotnet_diagnostic.CA1861.severity = none");

        Assert.Equal(["SY-GENERATED", "SY-SEVERITY"], [.. report.Findings.Select(f => f.RuleId)]);
        Assert.All(report.Findings, f => Assert.StartsWith(path, FindingFormat.Where(f), StringComparison.Ordinal));
    }

    [Fact]
    public void ConfigOutsideTheRepository_IsScannedAndReportedAtItsMakeRepoRelativePath()
    {
        string outside = _repo.OutsidePath(".editorconfig");
        File.WriteAllLines(outside, ["generated_code = true", "dotnet_diagnostic.CA1861.severity = none"]);
        _ = _repo.AddScanned("App", "net10.0", p => p with { ConfigFiles = [_repo.MainConfigPath, outside] });

        CheckReport report = _repo.Build();

        string expected = PathHelper.MakeRepoRelative(outside, _repo.Root);
        Assert.Equal(["SY-GENERATED", "SY-SEVERITY"], [.. report.Findings.Select(f => f.RuleId)]);
        Assert.Equal([expected + ":1:1", expected + ":2:1"], [.. report.Findings.Select(f => FindingFormat.Where(f)).Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public void ConfigUnderTheRepositoryGitDirectory_IsNotScanned() =>
        Assert.Empty(Scan(".git/info/.editorconfig", "generated_code = true").Findings);

    [Fact]
    public void ConfigOutsideTheRepositoryUnderADirectoryNamedGit_IsScanned()
    {
        string outside = _repo.OutsidePath(Path.Combine(".git", ".editorconfig"));
        _ = Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllLines(outside, ["generated_code = true"]);
        _ = _repo.AddScanned("App", "net10.0", p => p with { ConfigFiles = [_repo.MainConfigPath, outside] });

        Assert.Equal("SY-GENERATED", Assert.Single(_repo.Build().Findings).RuleId);
    }

    [Fact]
    public void MissingConfigFile_IsSkippedWithoutAProblem()
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with { ConfigFiles = [_repo.MainConfigPath, _repo.FullPath(".editorconfig")] });

        CheckReport report = _repo.Build();

        Assert.Empty(report.Findings);
        Assert.Empty(report.Problems);
    }

    [Fact]
    public void FindingSeenByTwoProjects_IsOneFindingListingBoth()
    {
        string file = _repo.WriteSource(".editorconfig", "dotnet_diagnostic.CA1031.severity = none");
        _ = _repo.AddScanned("Beta", "net10.0", p => p with { ConfigFiles = [_repo.MainConfigPath, file] });
        _ = _repo.AddScanned("Alpha", "net10.0", p => p with { ConfigFiles = [_repo.MainConfigPath, file] });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(["Alpha", "Beta"], finding.Projects);
        Assert.Equal(["net10.0"], finding.TargetFrameworks);
    }

    [Fact]
    public void SeveralBypassLines_AreOneFindingEach()
    {
        CheckReport report = Scan(".editorconfig",
            "[*.cs]",
            "generated_code = true",
            "dotnet_diagnostic.CA1861.severity = none",
            "dotnet_diagnostic.CA1031.severity = silent",
            "dotnet_analyzer_diagnostic.severity = none");

        Assert.Equal(
            ["SY-GENERATED", "SY-SEVERITY", "SY-SEVERITY", "SY-SEVERITY"],
            [.. report.Findings.Select(f => f.RuleId)]);
        Assert.Equal(
            [".editorconfig:2:1", ".editorconfig:3:1", ".editorconfig:4:1", ".editorconfig:5:1"],
            [.. report.Findings.Select(f => FindingFormat.Where(f))]);
    }
}
