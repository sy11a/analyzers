using System.Text;
using static Sy11a.Opsec.SmallTests.SyntheticShapes;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// The leak rows (case 0013 R-041): the violating corpus - every place a fragment can sit in tracked content, and one value of
/// every secret family and engagement kind - is run, and NONE of stdout, stderr (the REFUSE lines with it), the SARIF file and
/// the Markdown report holds any fragment in any case or compatibility form, any matched shape text in any case, any matched
/// line's text, or the path of the list file. The Markdown report is stdout: the shared
/// flow writes no Markdown file. Every fragment and marker is invented.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class LeakTests
{
    private static readonly string[] _fragments = ["zzqvendor", "zzqproject", "zzqcafé"];

    // The words around each match: unique, so a printed line of the scanned text cannot hide behind the mask.
    private static readonly string[] _lineMarkers = ["qqmarkalpha", "qqmarkbeta", "qqmarkgamma", "qqmarkdelta", "qqmarkepsilon", "qqmarkzeta", "qqmarketa", "qqmarktheta"];

    // The matched shape texts, and the pieces of them a partial print would still show: the filler run every synthetic token
    // carries, the invented mail domain, the PEM marker and the address tails.
    private static readonly string[] _shapeTexts =
    [
        .. OnePerSecretShape.Select(static shape => shape.Value),
        PublicEmail, PublicIpv4, PublicIpv6, "QQQQ", "zzqcorp", "BEGIN RSA", "22.33.44", "6789::abcd",
    ];

    private static string Fold(string text) => text.Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    private static async Task<OpsecFixture> ViolatingCorpusAsync()
    {
        OpsecFixture fixture = await OpsecFixture.CreateAsync(["# invented fragments only", .. _fragments]);
        fixture.Write("docs/notes.md", "intro\nqqmarkalpha ZZQVendor qqmarkbeta\n");
        fixture.Write("src/Zzqproject/Service.cs", "namespace Clean;\n");
        fixture.Write("src/config.txt", "qqmarkgamma ｚｚｑｐｒｏｊｅｃｔ qqmarkdelta\n");
        fixture.Write("src/menu.txt", "qqmarkepsilon ZZQCAFÉ zzqcafé qqmarkzeta\n");
        fixture.WriteBytes("assets/blob.bin", [0x00, .. "ZZQVENDOR"u8, 0x00]);
        fixture.WriteBytes("assets/utf16.txt", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("zzqProject in utf-16\n")]);
        fixture.Write(
            "sy11a-analyzers.json",
            """{"schemaVersion":1,"opsec":{"allowPaths":[{"path":"zzqvendor/**","rules":["SYO0002"],"reason":"keys of zzqproject"}]}}""");
        // One line per secret family and per engagement kind, each between two markers.
        fixture.Write("config/keys.env", string.Concat(OnePerSecretShape.Select(static shape => "qqmarketa " + shape.Value + " qqmarktheta\n")));
        fixture.Write("docs/contacts.md", "qqmarketa " + PublicEmail + " qqmarktheta\nqqmarketa " + PublicIpv4 + " qqmarktheta\nqqmarketa " + PublicIpv6 + " qqmarktheta\n");
        if (!OperatingSystem.IsWindows())
        {
            _ = File.CreateSymbolicLink(fixture.FullPath("current"), "releases/zzqvendor");
        }

        await fixture.CommitAllAsync();
        return fixture;
    }

    private static void AssertNoLeak(string surface, string text, OpsecFixture fixture)
    {
        string folded = Fold(text);
        foreach (string fragment in _fragments)
        {
            Assert.False(text.Contains(fragment, StringComparison.OrdinalIgnoreCase), surface + " holds the fragment " + fragment);
            Assert.False(folded.Contains(Fold(fragment), StringComparison.Ordinal), surface + " holds a compatibility form of " + fragment);
        }

        foreach (string marker in _lineMarkers)
        {
            Assert.False(text.Contains(marker, StringComparison.OrdinalIgnoreCase), surface + " holds the matched line around " + marker);
        }

        foreach (string shape in _shapeTexts)
        {
            Assert.False(text.Contains(shape, StringComparison.OrdinalIgnoreCase), surface + " holds the matched shape text " + shape[..4] + "...");
        }

        Assert.False(text.Contains(fixture.ListPath, StringComparison.Ordinal), surface + " names the list file");
        Assert.False(text.Contains(fixture.SideDirectory, StringComparison.Ordinal), surface + " names the list's directory");
        Assert.False(text.Contains("protected.txt", StringComparison.Ordinal), surface + " names the list file");
    }

    [Theory]
    [InlineData("--full")]
    [InlineData("--staged")]
    public async Task No_output_of_the_violating_corpus_holds_a_fragment_a_matched_line_or_the_list_pathAsync(string mode)
    {
        using OpsecFixture fixture = await ViolatingCorpusAsync();
        if (mode is "--staged")
        {
            // The same corpus staged on an empty history: the staged mode scans every path of it.
            await fixture.GitAsync("update-ref", "-d", "HEAD");
        }

        string output = Path.Combine(fixture.Repository, "out", "check.sarif");

        OpsecRun run = await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, "check", mode, "--output", output);

        Assert.True(run.ExitCode is 1, run.Describe());
        OpsecSarif sarif = OpsecSarif.Read(output);
        // 9 SYO0001 hits (8 without the symbolic link), 8 secret families, 3 engagement kinds.
        int expected = (OperatingSystem.IsWindows() ? 8 : 9) + OnePerSecretShape.Count + 3;
        Assert.Equal(expected, sarif.Results.Count);
        Assert.Equal(expected, run.RefuseLines.Count);
        AssertNoLeak("stdout (the Markdown report)", run.Output, fixture);
        AssertNoLeak("stderr", run.Error, fixture);
        AssertNoLeak("the SARIF file", sarif.Text, fixture);
        foreach (string value in sarif.AllStrings)
        {
            AssertNoLeak("a SARIF string", value, fixture);
        }
    }

    [Fact]
    public async Task A_path_that_holds_a_shape_is_masked_in_every_outputAsync()
    {
        // FAILING UNTIL FIXED: the shown path of a file is masked for the protected fragments only (ProtectedText.Mask in
        // CheckCommand), so a path that holds a secret or an email - a finding at 1:1 of that path (R-004) - is printed whole in
        // the SARIF uri, the Markdown report and the REFUSE line's location.
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        await fixture.CommitAsync(("keys/" + Token("ghp_", 'Q', 36) + ".txt", "clean\n"), ("people/" + PublicEmail + "/notes.md", "clean\n"));
        string output = Path.Combine(fixture.Repository, "out", "check.sarif");

        OpsecRun run = await OpsecTool.RunAsync(fixture.Repository, fixture.ListPath, "check", "--full", "--output", output);

        Assert.True(run.ExitCode is 1, run.Describe());
        OpsecSarif sarif = OpsecSarif.Read(output);
        Assert.Equal(["SYO0002", "SYO0003"], sarif.Results.Select(static result => result.RuleId), StringComparer.Ordinal);
        AssertNoLeak("stdout (the Markdown report)", run.Output, fixture);
        AssertNoLeak("stderr", run.Error, fixture);
        foreach (string value in sarif.AllStrings)
        {
            AssertNoLeak("a SARIF string", value, fixture);
        }
    }

    [Fact]
    public async Task A_finding_on_a_text_line_never_prints_that_lineAsync()
    {
        // The Markdown snippet regression: the shared report prints the source line of a finding for the other gates; the
        // opsec gate binds it off, so the line - the leak itself - is never read back from the working tree.
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        fixture.Write("docs/plan.md", "qqmarkalpha\nqqmarkbeta the zzqvendor plan qqmarkgamma\n");
        await fixture.CommitAllAsync();

        OpsecRun run = await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, "check", "--full");

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Contains("docs/plan.md", run.Output, StringComparison.Ordinal);
        Assert.Contains("protected identifier (list entry 1)", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("qqmark", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("plan qq", run.Output, StringComparison.Ordinal);
    }

    // The repository directory of the M4 rows: a checkout named after the client, the way a pentest checkout often is.
    private const string ClientCheckout = "acme-zzqvendor-pentest";

    // Every surface of a run - stdout, stderr, the SARIF text and every string in it - holds no spelling of the fragment.
    private static void AssertNoFragment(OpsecRun run, string? sarifPath, string fragment)
    {
        Assert.False(run.Output.Contains(fragment, StringComparison.OrdinalIgnoreCase), "stdout holds the fragment: " + run.Describe());
        Assert.False(run.Error.Contains(fragment, StringComparison.OrdinalIgnoreCase), "stderr holds the fragment: " + run.Describe());
        if (sarifPath is null)
        {
            return;
        }

        Assert.True(File.Exists(sarifPath), run.Describe());
        OpsecSarif sarif = OpsecSarif.Read(sarifPath);
        Assert.False(sarif.Text.Contains(fragment, StringComparison.OrdinalIgnoreCase), "the SARIF file holds the fragment");
        IReadOnlyList<string> strings = sarif.AllStrings;
        Assert.NotEmpty(strings);
        Assert.All(strings, value => Assert.False(value.Contains(fragment, StringComparison.OrdinalIgnoreCase), "a SARIF string holds the fragment"));
    }

    [Theory]
    // M4 of the review of #1300/#1305: the repository root's absolute path - the SARIF's originalUriBaseIds and the
    // `sarif: <path>` line of the default report path under the root - is shown text like any other.
    [InlineData("--full", "a zzqvendor line\n", 2)]
    [InlineData("--full", "clean\n", 1)]
    [InlineData("--staged", "a zzqvendor line\n", 2)]
    public async Task A_repository_directory_named_after_a_fragment_is_never_shownAsync(string mode, string content, int findings)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateNamedAsync(ClientCheckout, "zzqvendor");
        await fixture.StageAsync("notes.txt", content);
        await fixture.StageAsync("config/keys.env", Token("ghp_", 'Q', 36) + "\n");

        OpsecRun run = await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, "check", mode);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal(findings, OpsecSarif.Read(fixture.DefaultSarif).Results.Count);
        Assert.Contains("sarif: ", run.Output, StringComparison.Ordinal);
        AssertNoFragment(run, fixture.DefaultSarif, "zzqvendor");
    }

    [Fact]
    public async Task A_clean_run_in_a_repository_named_after_a_fragment_never_shows_itAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateNamedAsync(ClientCheckout, "zzqvendor");

        OpsecRun run = await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, "check", "--full");

        Assert.True(run.ExitCode is 0, run.Describe());
        AssertNoFragment(run, fixture.DefaultSarif, "zzqvendor");
    }

    [Fact]
    public async Task An_output_path_under_a_repository_named_after_a_fragment_is_never_shownAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateNamedAsync(ClientCheckout, "zzqvendor");
        string output = Path.Combine(fixture.Repository, "out", "zzqvendor-report.sarif");

        OpsecRun run = await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, "check", "--full", "--output", output);

        Assert.True(run.ExitCode is 0, run.Describe());
        AssertNoFragment(run, output, "zzqvendor");
    }

    [Fact]
    public async Task The_workspace_refusal_of_a_repository_named_after_a_fragment_never_shows_itAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixture creates a POSIX symbolic link");
        using OpsecFixture fixture = await OpsecFixture.CreateNamedAsync(ClientCheckout, "zzqvendor");
        // A link at artifacts/ that leaves the tree: the report write is refused with SY-WORKSPACE, and its message names
        // the report path under the root.
        _ = Directory.CreateSymbolicLink(Path.Combine(fixture.Repository, "artifacts"), Directory.CreateDirectory(Path.Combine(fixture.SideDirectory, "out")).FullName);

        OpsecRun run = await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, "check", "--full");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-WORKSPACE", run.Error, StringComparison.Ordinal);
        AssertNoFragment(run, sarifPath: null, "zzqvendor");
    }

    [Fact]
    public async Task A_run_in_a_directory_named_after_a_fragment_outside_every_work_tree_never_shows_itAsync()
    {
        // M4: the SYO-NOREPO messages are built before a root is known; the directory's name is the client's all the same.
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        string directory = Directory.CreateDirectory(Path.Combine(fixture.SideDirectory, "zzqvendor-notes")).FullName;
        string output = Path.Combine(fixture.SideDirectory, "norepo.sarif");

        OpsecRun run = await OpsecTool.RunChildAsync(directory, fixture.ListPath, "check", "--full", "--output", output);

        Assert.True(run.ExitCode is 2, run.Describe());
        new OpsecResult(run, output).AssertRefused("SYO-NOREPO", "not a git work tree");
        AssertNoFragment(run, output, "zzqvendor");
    }

    [Fact]
    public async Task A_target_named_after_a_fragment_that_does_not_exist_is_never_shownAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        string output = Path.Combine(fixture.SideDirectory, "absent.sarif");

        OpsecRun run = await OpsecTool.RunChildAsync(
            fixture.Repository,
            fixture.ListPath,
            "check",
            "--full",
            Path.Combine(fixture.SideDirectory, "zzqvendor-absent"),
            "--output",
            output);

        Assert.True(run.ExitCode is 2, run.Describe());
        new OpsecResult(run, output).AssertRefused("SYO-NOREPO", "not a git work tree: the target does not exist");
        AssertNoFragment(run, output, "zzqvendor");
    }

    [Fact]
    public async Task A_fragment_that_straddles_the_cut_of_a_long_shown_path_is_not_partly_shownAsync()
    {
        // m3 of the review of #1300/#1305: a shown text is cut at 200 characters (ShownText.Of); cut first and masked after, a
        // fragment across the cut leaves its head behind, which no longer matches. The target's fragment starts five
        // characters before the cut.
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        string output = Path.Combine(fixture.SideDirectory, "long.sarif");
        int padding = 195 - (fixture.SideDirectory.Length + 1);
        Assert.SkipWhen(padding < 1, "the temp directory's path is too long for the row");
        string target = Path.Combine(fixture.SideDirectory, new string('a', padding) + "zzqvendor-absent");
        Assert.Equal(195, target.IndexOf("zzqvendor", StringComparison.Ordinal));

        OpsecRun run = await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, "check", "--full", target, "--output", output);

        Assert.True(run.ExitCode is 2, run.Describe());
        AssertNoFragment(run, output, "zzqve");
    }

    [Fact]
    public async Task A_fragment_inside_an_email_shaped_path_takes_the_whole_address_with_itAsync()
    {
        // m1 of the review of #1300/#1305: the fragment and the email are both masked on the original path; masking the
        // fragment first left "***@<domain>" behind, which the email shape no longer matched, and the domain was printed.
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("alice.smith");
        await fixture.CommitAsync((string.Concat("contacts/alice.", "smith@", "zzqcorp", ".io.md"), "clean\n"));
        string output = Path.Combine(fixture.SideDirectory, "contacts.sarif");

        OpsecRun run = await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, "check", "--full", "--output", output);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal(["SYO0001", "SYO0003"], OpsecSarif.Read(output).Results.Select(static result => result.RuleId), StringComparer.Ordinal);
        AssertNoFragment(run, output, "zzqcorp");
        AssertNoFragment(run, output, "alice");
    }

    // The base of the SARIF when the mask sends the whole root: a fixed placeholder, never a path resolved from the masked text.
    private const string MaskedRootUri = "file:///***/";

    // Every surface of a run holds no spelling of the fragment in any case or compatibility form, and no part of the
    // directory the repository sits in: a masked root the run resolved against its own working directory would show both.
    private static void AssertNoFoldedFragmentNorBase(OpsecRun run, OpsecSarif sarif, string fragment, OpsecFixture fixture)
    {
        string repositoryBase = Path.GetDirectoryName(fixture.Repository)!;
        string needle = Fold(fragment);
        foreach ((string surface, string text) in new[] { ("stdout", run.Output), ("stderr", run.Error), ("the SARIF file", sarif.Text) }
            .Concat(sarif.AllStrings.Select(static value => ("a SARIF string", value))))
        {
            Assert.False(Fold(text).Contains(needle, StringComparison.Ordinal), surface + " holds a compatibility form of the fragment: " + run.Describe());
            Assert.False(text.Contains(repositoryBase, StringComparison.Ordinal), surface + " names the directory of the repository: " + run.Describe());
            Assert.False(text.Contains(Path.GetFileName(repositoryBase), StringComparison.Ordinal), surface + " names the directory of the repository: " + run.Describe());
        }
    }

    // Stages notes.txt with the content and runs the built tool in the repository in the mode.
    private static async Task<OpsecRun> StageNotesAndCheckAsync(OpsecFixture fixture, string mode, string content)
    {
        await fixture.StageAsync("notes.txt", content);
        return await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, "check", mode);
    }

    [Theory]
    // N1 of the review of #1307: a root that holds the fragment only in a compatibility form (full width) is masked whole
    // ("***"); resolved as a path, that "***" became <cwd>/***, and the hook's cwd IS the root - the SRCROOT showed the very
    // directory the fallback hides.
    [InlineData("--full")]
    [InlineData("--staged")]
    public async Task A_repository_directory_with_a_compatibility_form_of_a_fragment_never_resolves_against_the_working_directoryAsync(string mode)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateNamedAsync("acme-\uFF5A\uFF5A\uFF51\uFF56\uFF45\uFF4E\uFF44\uFF4F\uFF52-pentest", "zzqvendor");

        OpsecRun run = await StageNotesAndCheckAsync(fixture, mode, "a zzqvendor line\n");

        Assert.True(run.ExitCode is 1, run.Describe());
        OpsecSarif sarif = OpsecSarif.Read(fixture.DefaultSarif);
        _ = Assert.Single(sarif.Results);
        Assert.Equal(MaskedRootUri, sarif.SourceRoot);
        Assert.Contains("sarif: ", run.Output, StringComparison.Ordinal);
        AssertNoFoldedFragmentNorBase(run, sarif, "zzqvendor", fixture);
    }

    [Theory]
    // n2 of the review of #1307: a list refused for one bad line (too short; a format character) masked nothing, so the
    // SRCROOT and the `sarif:` line named the client through the lines that do parse.
    [InlineData("--full", "zq")]
    [InlineData("--staged", "zq")]
    [InlineData("--full", "zzq\u200Bmark")]
    public async Task A_list_refused_for_one_bad_line_still_never_shows_its_other_fragments_in_the_rootAsync(string mode, string badLine)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateNamedAsync(ClientCheckout, "zzqvendor", "# comment", badLine);

        OpsecRun run = await StageNotesAndCheckAsync(fixture, mode, "clean\n");

        Assert.True(run.ExitCode is 2, run.Describe());
        new OpsecResult(run, fixture.DefaultSarif).AssertRefused("SYO-LIST", "line 3 of the list");
        Assert.Contains("sarif: ", run.Output, StringComparison.Ordinal);
        AssertNoFragment(run, fixture.DefaultSarif, "zzqvendor");
        NoEcho.AssertNone(run.Output + run.Error + OpsecSarif.Read(fixture.DefaultSarif).Text, "zzq", "u200B");
    }

    [Fact]
    public async Task A_refused_run_masks_the_shapes_in_its_target_and_its_output_pathAsync()
    {
        // n3 of the review of #1307: a refused run loaded the fragments for its mask but not the shapes, so a NOREPO target
        // that holds a token and an --output path that holds an email were printed whole.
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        string output = Path.Combine(fixture.SideDirectory, PublicEmail, "check.sarif");
        string target = Path.Combine(fixture.SideDirectory, Token("ghp_", 'Q', 36));

        OpsecRun run = await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, "check", "--full", target, "--output", output);

        Assert.True(run.ExitCode is 2, run.Describe());
        new OpsecResult(run, output).AssertRefused("SYO-NOREPO", "not a git work tree: the target does not exist");
        AssertNoFragment(run, output, "QQQQ");
        AssertNoFragment(run, output, "zzqcorp");
        AssertNoFragment(run, output, "someone@");
    }
}
