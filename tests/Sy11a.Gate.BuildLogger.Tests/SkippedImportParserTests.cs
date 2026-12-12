using System.Globalization;

namespace Sy11a.Gate.BuildLogger.Tests;

// #482: the parser of MSBuild's "import was skipped" text, for the six templates of SDK 10.0.106.
public sealed class SkippedImportParserTests
{
    private const string Importer = "/work/App/App.csproj";

    private static string Message(string project, string importer, int line, int column, string reason)
        => string.Create(CultureInfo.InvariantCulture, $"Project \"{project}\" was not imported by \"{importer}\" at ({line},{column}), due to {reason}");

    private static string FalseCondition(string condition, string evaluated)
        => $"false condition; ({condition}) was evaluated as ({evaluated}).";

    private static SkippedImport Parse(string message)
    {
        Assert.True(SkippedImportParser.TryParse(message, out SkippedImport? import), message);
        return import;
    }

    private static IReadOnlyList<string> CandidatesOfCondition(string evaluated)
        => Parse(Message("/tmp/a.props", Importer, 1, 1, FalseCondition("x", evaluated))).Candidates;

    [Fact]
    public void AllSixTemplates_AreKnown_AndOnlyTheThreePathBearingOnesYieldCandidates()
    {
        (string Reason, SkippedImportKind Kind, string[] Candidates)[] templates =
        [
            (FalseCondition("Exists('$(P)')", "Exists('/tmp/p/a.props')"), SkippedImportKind.FalseCondition, ["/tmp/p/a.props"]),
            ("no matching files.", SkippedImportKind.NoMatches, ["/tmp/p/*.props"]),
            ("the file not existing.", SkippedImportKind.MissingFile, ["/tmp/p/*.props"]),
            ("the file being empty.", SkippedImportKind.EmptyFile, []),
            ("the file being invalid.", SkippedImportKind.InvalidFile, []),
            ("the expression evaluating to an empty string.", SkippedImportKind.ExpressionEvaluatedToEmpty, []),
        ];

        foreach ((string reason, SkippedImportKind kind, string[] candidates) in templates)
        {
            SkippedImport import = Parse(Message("/tmp/p/*.props", Importer, 12, 5, reason));

            Assert.Equal(kind, import.Kind);
            Assert.Equal(Importer, import.ImportingFile);
            Assert.Equal((12, 5), (import.Line, import.Column));
            Assert.Equal(candidates, import.Candidates);
        }
    }

    [Fact]
    public void FalseCondition_WithSeveralExistsArguments_ListsEachInOrder()
    {
        IReadOnlyList<string> candidates = CandidatesOfCondition("Exists('/tmp/a.props') And Exists('/tmp/b.props') Or Exists('/run/user/1000/c.props')");

        Assert.Equal(["/tmp/a.props", "/tmp/b.props", "/run/user/1000/c.props"], candidates);
    }

    [Fact]
    public void FalseCondition_AcceptsSingleQuotedDoubleQuotedAndUnquotedArguments()
    {
        IReadOnlyList<string> candidates = CandidatesOfCondition("Exists('/tmp/single.props') And Exists(\"/tmp/double.props\") And Exists( /tmp/bare.props )");

        Assert.Equal(["/tmp/single.props", "/tmp/double.props", "/tmp/bare.props"], candidates);
    }

    [Fact]
    public void FalseCondition_AbsolutizesARelativePathAgainstTheImportersDirectory()
    {
        SkippedImport import = Parse(Message("shared/a.props", "/tmp/repo/sub/App.csproj", 3, 4, FalseCondition("Exists('shared/a.props')", "Exists('../shared/a.props')")));

        Assert.Equal(["/tmp/repo/shared/a.props"], import.Candidates);
    }

    [Fact]
    public void FalseCondition_KeepsAnAbsolutePathAsItIs_AndDropsAnEmptyArgument()
    {
        IReadOnlyList<string> candidates = CandidatesOfCondition("Exists('') And Exists('/tmp/x/../y.props')");

        Assert.Equal(["/tmp/y.props"], candidates);
    }

    [Fact]
    public void FalseCondition_WithParenthesesInsideTheCondition_StillFindsTheArguments()
    {
        SkippedImport import = Parse(Message(
            "/tmp/a.props",
            Importer,
            2,
            2,
            FalseCondition("('$(A)' == '' And Exists('$(P)'))", "('x (y)' == '' And Exists('/tmp/p (1)/a.props'))")));

        Assert.Equal(SkippedImportKind.FalseCondition, import.Kind);
        Assert.Equal(["/tmp/p (1)/a.props"], import.Candidates);
    }

    [Fact]
    public void FalseCondition_WithoutExists_HasNoCandidates()
    {
        SkippedImport import = Parse(Message("a.props", Importer, 1, 1, FalseCondition("'$(A)' == 'b'", "'a' == 'b'")));

        Assert.Equal(SkippedImportKind.FalseCondition, import.Kind);
        Assert.Empty(import.Candidates);
    }

    [Fact]
    public void NoMatches_KeepsTheWildcardAsTheCandidate()
    {
        SkippedImport import = Parse(Message("/tmp/shared/**/*.props", Importer, 7, 3, "no matching files."));

        Assert.Equal(SkippedImportKind.NoMatches, import.Kind);
        Assert.Equal(["/tmp/shared/**/*.props"], import.Candidates);
    }

    [Fact]
    public void CouldNotResolveSdk_IsKnown_WithNoCandidates()
    {
        SkippedImport import = Parse("Could not resolve SDK \"Does.Not.Exist/1.0.0\". Exactly one of the probing messages is shown.");

        Assert.Equal(SkippedImportKind.CouldNotResolveSdk, import.Kind);
        Assert.Empty(import.Candidates);
    }

    [Fact]
    public void FalseCondition_WithASpaceBetweenExistsAndTheParenthesis_StillFindsTheArgument()
    {
        IReadOnlyList<string> candidates = CandidatesOfCondition("Exists ('/tmp/x')");

        Assert.Equal(["/tmp/x"], candidates);
    }

    [Theory]
    [InlineData("the file not existing.", "MissingFile")]
    [InlineData("no matching files.", "NoMatches")]
    public void APercentEscapedPath_IsUnescapedInTheCandidate(string reason, string kind)
    {
        SkippedImport import = Parse(Message("/tmp/a%28b%29%3Bc/*.props", Importer, 2, 2, reason));

        Assert.Equal(kind, import.Kind.ToString());
        Assert.Equal(["/tmp/a(b);c/*.props"], import.Candidates);
    }

    [Fact]
    public void APercentNotFollowedByTwoHexDigits_StaysAsItIs()
    {
        SkippedImport import = Parse(Message("/tmp/100%/a%2/b%zz/c%2g.props", Importer, 2, 2, "the file not existing."));

        Assert.Equal(["/tmp/100%/a%2/b%zz/c%2g.props"], import.Candidates);
    }

    [Theory]
    [InlineData("because I said so.")]
    [InlineData("the file being tiny.")]
    [InlineData("the file not existing")]
    [InlineData("no matching files")]
    [InlineData("false condition; (a) was evaluated as (b)")]
    [InlineData("")]
    public void UnknownReasonText_IsNotParsed(string reason)
    {
        Assert.False(SkippedImportParser.TryParse(Message("/tmp/a.props", Importer, 1, 1, reason), out SkippedImport? import));
        Assert.Null(import);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("Project \"/tmp/a.props\" was imported by \"/work/App.csproj\" at (1,1).")]
    [InlineData("Project \"/tmp/a.props\" was not imported by \"/work/App.csproj\" at (x,1), due to the file not existing.")]
    [InlineData("Project \"/tmp/a.props\" was not imported by \"/work/App.csproj\" at (1,1) due to the file not existing.")]
    [InlineData("Project \"/tmp/a.props\" was not imported by \"/work/App.csproj\" at (99999999999,1), due to the file not existing.")]
    public void TextThatIsNotTheShapeAtAll_IsNotParsed(string text)
    {
        Assert.False(SkippedImportParser.TryParse(text, out SkippedImport? import));
        Assert.Null(import);
    }

    [Fact]
    public void FalseCondition_WithAnUnquotedPathContainingASpace_KeepsTheWholePath()
    {
        IReadOnlyList<string> candidates = CandidatesOfCondition("Exists( /tmp/a b.props )");

        Assert.Equal(["/tmp/a b.props"], candidates);
    }

    // MSBuild reads `\` as `/` when probing on Unix, but the logged condition keeps the backslash.
    [Fact]
    public void FalseCondition_WithABackslashBeforeTheFileName_IsNormalisedAndKeptByUnderTmpfs()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Backslash normalisation is MSBuild's Unix behaviour.");

        IReadOnlyList<string> candidates = CandidatesOfCondition("Exists('/tmp/shared\\policy.props')");

        Assert.Equal(["/tmp/shared/policy.props"], candidates);
        Assert.Equal(candidates, SkippedImportParser.UnderTmpfs(candidates));
    }

    [Fact]
    public void FalseCondition_WithOnlyBackslashesAfterTmp_IsNormalisedAndKeptByUnderTmpfs()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Backslash normalisation is MSBuild's Unix behaviour.");

        IReadOnlyList<string> candidates = CandidatesOfCondition("Exists('/tmp\\shared\\x.props')");

        Assert.Equal(["/tmp/shared/x.props"], candidates);
        Assert.Equal(candidates, SkippedImportParser.UnderTmpfs(candidates));
    }

    [Fact]
    public void MissingFile_WithBackslashes_IsNormalised()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Backslash normalisation is MSBuild's Unix behaviour.");

        SkippedImport import = Parse(Message("/tmp\\shared\\x.props", Importer, 2, 2, "the file not existing."));

        Assert.Equal(SkippedImportKind.MissingFile, import.Kind);
        Assert.Equal(["/tmp/shared/x.props"], import.Candidates);
    }

    // #607: a relative backslash path is normalised before it is combined with the importer's directory.
    [Fact]
    public void MissingFile_WithARelativeBackslashPath_IsNormalisedBeforeItIsCombined()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Backslash normalisation is MSBuild's Unix behaviour.");

        SkippedImport import = Parse(Message("..\\shared\\x.props", "/tmp/repo/sub/App.csproj", 2, 2, "the file not existing."));

        Assert.Equal(["/tmp/repo/shared/x.props"], import.Candidates);
    }

    // #607: a wildcard candidate with backslashes keeps its wildcard once the separators are normalised.
    [Fact]
    public void NoMatches_WithBackslashes_IsNormalisedAndKeepsTheWildcard()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Backslash normalisation is MSBuild's Unix behaviour.");

        SkippedImport import = Parse(Message("/tmp\\shared\\**\\*.props", Importer, 7, 3, "no matching files."));

        Assert.Equal(SkippedImportKind.NoMatches, import.Kind);
        Assert.Equal(["/tmp/shared/**/*.props"], import.Candidates);
    }

    [Fact]
    public void UnderTmpfs_KeepsPathsEqualToOrBelowTheTmpfsMounts()
    {
        // #1465: the closed tmpfs covers all of /run, so /run itself and every path under it (/run/user's as before) is kept.
        IReadOnlyList<string> kept = SkippedImportParser.UnderTmpfs(["/tmp", "/tmp/x", "/run/user/1000/x", "/run/user", "/run", "/run/usermore/a", "/run/other"]);

        Assert.Equal(["/tmp", "/tmp/x", "/run/user/1000/x", "/run/user", "/run", "/run/usermore/a", "/run/other"], kept);
    }

    // #1465 review: /var/run is the legacy spelling of the closed /run (a link to it), so a candidate spelled there is kept, in
    // the spelling the build used; a look-alike of it is not.
    [Fact]
    public void UnderTmpfs_KeepsVarRunCandidatesAsSpelled_AndDropsItsLookalikes()
    {
        IReadOnlyList<string> kept = SkippedImportParser.UnderTmpfs(["/var/run", "/var/run/x.targets", "/var/runx/a", "/var/run-x/a"]);

        Assert.Equal(["/var/run", "/var/run/x.targets"], kept);
    }

    [Fact]
    public void UnderTmpfs_DropsLookalikesAndOtherPaths()
    {
        IReadOnlyList<string> kept = SkippedImportParser.UnderTmpfs(["/tmpx", "/tmpx/a", "/var/tmp/a", "/runx/a", "/run-other/a", "/work/a", "relative/a", string.Empty]);

        Assert.Empty(kept);
    }

    [Fact]
    public void UnderTmpfs_ListsEachPathOnce_InInputOrder()
    {
        IReadOnlyList<string> kept = SkippedImportParser.UnderTmpfs(["/tmp/b", "/tmp/a", "/tmp/b", "/work/a", "/tmp/a"]);

        Assert.Equal(["/tmp/b", "/tmp/a"], kept);
    }
}
