using System.Globalization;
using System.Text;
using System.Text.Json;
using static Sy11a.Docs.Tests.LinkTestSupport;

namespace Sy11a.Docs.Tests;

/// <summary>
/// SYD0007, the <c>opencode.json</c> <c>instructions</c> entries, through <c>check --full</c> on fixture repositories (case 0009 R-051):
/// an entry that matches no tracked file is a finding at its line; a config that is missing, broken or has no entries is no finding here.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class InstructionsCheckTests
{
    // Fixture repositories (each with a lone AGENTS.md) and their findings, as "rule path:line: message".
    public static TheoryData<string[], string[]> Fixtures { get; } = new()
    {
        // No config, a config that is not JSON, a config with no instructions, instructions that are no array.
        { ["AGENTS.md=# Agents\n"], [] },
        { ["AGENTS.md=# Agents\n", "opencode.json={"], [] },
        { ["AGENTS.md=# Agents\n", "opencode.json={\"model\": \"x\"}"], [] },
        { ["AGENTS.md=# Agents\n", "opencode.json={\"instructions\": \"docs/none.md\"}"], [] },
        { ["AGENTS.md=# Agents\n", "opencode.json=[\"docs/none.md\"]"], [] },
        // An entry that is a URL, or no string, names no file of the repository.
        { ["AGENTS.md=# Agents\n", "opencode.json={\"instructions\": [\"https://example.com/rules.md\", \"HTTP://EXAMPLE.COM/x.md\"]}"], [] },
        { ["AGENTS.md=# Agents\n", "opencode.json={\"instructions\": [1, null, {\"a\": \"none.md\"}]}"], [] },
        // Entries whose globs match tracked files.
        {
            ["AGENTS.md=# Agents\n", "docs/x/y.md=# Y\n", "README.md=# R\n", "opencode.json={\"instructions\": [\"docs/**/*.md\", \"{AGENTS,README}.md\", \"./AGENTS.md\", \"docs/x/?.md\", \"**\"]}"],
            []
        },
        // An entry that matches nothing is a finding at the line of the entry.
        {
            ["AGENTS.md=# Agents\n", "opencode.json={\n  \"instructions\": [\n    \"AGENTS.md\",\n    \"docs/none/*.md\"\n  ]\n}\n"],
            ["SYD0007 opencode.json:4: instructions entry 'docs/none/*.md' matches no tracked file"]
        },
        {
            ["AGENTS.md=# Agents\n", "opencode.json={\"instructions\": [\"agents.md\", \"https://example.com/x.md\", \"docs/*.md\"]}"],
            ["SYD0007 opencode.json:1: instructions entry 'agents.md' matches no tracked file", "SYD0007 opencode.json:1: instructions entry 'docs/*.md' matches no tracked file"]
        },
        // An entry that holds a control character (a JSON escape) names it as '?': the message stays one line.
        { ["AGENTS.md=# Agents\n", "opencode.json={\"instructions\": [\"a\\tb.md\", \"c\\nd.md\"]}"], ["SYD0007 opencode.json:1: instructions entry 'a?b.md' matches no tracked file", "SYD0007 opencode.json:1: instructions entry 'c?d.md' matches no tracked file"] },
        // A directory is no file: an entry must match a tracked file.
        { ["AGENTS.md=# Agents\n", "docs/a.md=# A\n", "opencode.json={\"instructions\": [\"docs\"]}"], ["SYD0007 opencode.json:1: instructions entry 'docs' matches no tracked file"] },
        { ["AGENTS.md=# Agents\n", "docs/a.md=# A\n", "opencode.json={\"instructions\": [\"*.md\", \"docs/*\"]}"], [] },
        // An entry whose braces hold no outside shape is expanded and matched per alternative: an entry whose alternatives match
        // nothing is one finding that names the entry as written (#861).
        { ["AGENTS.md=# Agents\n", "opencode.json={\"instructions\": [\"{a,b}/none.md\"]}"], ["SYD0007 opencode.json:1: instructions entry '{a,b}/none.md' matches no tracked file"] },
        // The line of a finding is the line of the entry, not the first line the same text stands on under another key (#745).
        {
            ["AGENTS.md=# Agents\n", "opencode.json={\n  \"description\": \"docs/missing.md\",\n  \"instructions\": [\n    \"docs/missing.md\"\n  ]\n}\n"],
            ["SYD0007 opencode.json:4: instructions entry 'docs/missing.md' matches no tracked file"]
        },
        // Two entries that match nothing, on lines of their own, are one finding each, each at its own line.
        {
            ["AGENTS.md=# Agents\n", "opencode.json={\n  \"instructions\": [\n    \"a/none.md\",\n    \"AGENTS.md\",\n\n    \"b/none.md\"\n  ]\n}\n"],
            ["SYD0007 opencode.json:3: instructions entry 'a/none.md' matches no tracked file", "SYD0007 opencode.json:6: instructions entry 'b/none.md' matches no tracked file"]
        },
        // Multi-byte UTF-8 text on earlier lines and CRLF line endings leave the line of an entry right.
        {
            ["AGENTS.md=# Agents\n", "opencode.json={\n  \"description\": \"Правила — ünïcödé ✓ 🚀\",\n  \"x\": \"日本語\",\n  \"instructions\": [\"docs/none.md\"]\n}\n"],
            ["SYD0007 opencode.json:4: instructions entry 'docs/none.md' matches no tracked file"]
        },
        {
            ["AGENTS.md=# Agents\n", "opencode.json={\r\n  \"instructions\": [\r\n    \"AGENTS.md\",\r\n    \"docs/none.md\"\r\n  ]\r\n}\r\n"],
            ["SYD0007 opencode.json:4: instructions entry 'docs/none.md' matches no tracked file"]
        },
        // An instructions key of a nested object is no instructions key of the config.
        { ["AGENTS.md=# Agents\n", "opencode.json={\n  \"agent\": {\n    \"instructions\": [\"docs/none.md\"]\n  }\n}\n"], [] },
        {
            ["AGENTS.md=# Agents\n", "opencode.json={\n  \"agent\": {\"instructions\": [\"docs/root.md\"]},\n  \"instructions\": [\n    \"docs/root.md\"\n  ]\n}\n"],
            ["SYD0007 opencode.json:4: instructions entry 'docs/root.md' matches no tracked file"]
        },
        // A root object that holds the instructions key more than once is worth the last one only.
        {
            ["AGENTS.md=# Agents\n", "opencode.json={\n  \"instructions\": [\"docs/last.md\"],\n  \"instructions\": [\n    \"docs/last.md\"\n  ]\n}\n"],
            ["SYD0007 opencode.json:4: instructions entry 'docs/last.md' matches no tracked file"]
        },
        { ["AGENTS.md=# Agents\n", "opencode.json={\n  \"instructions\": [\"docs/first.md\"],\n  \"instructions\": \"docs/last.md\"\n}\n"], [] },
        { ["AGENTS.md=# Agents\n", "opencode.json={\n  \"instructions\": [\"docs/first.md\"],\n  \"instructions\": {\"a\": [\"docs/last.md\"]}\n}\n"], [] },
        // The key is matched by its unescaped name.
        {
            ["AGENTS.md=# Agents\n", "opencode.json={\n  \"\\u0069nstructions\": [\n    \"docs/none.md\"\n  ]\n}\n"],
            ["SYD0007 opencode.json:3: instructions entry 'docs/none.md' matches no tracked file"]
        },
        // Items that are no string, and nested arrays and objects, are skipped; the strings after them still count, at their lines.
        {
            ["AGENTS.md=# Agents\n", "opencode.json={\n  \"instructions\": [\n    1, true, null,\n    [\"docs/inner.md\", [\"docs/deeper.md\"]],\n    {\"a\": [\"docs/object.md\"]},\n    \"docs/none.md\"\n  ]\n}\n"],
            ["SYD0007 opencode.json:6: instructions entry 'docs/none.md' matches no tracked file"]
        },
        // An entry written with JSON escapes is reported as its unescaped pattern, at the line of the entry.
        {
            ["AGENTS.md=# Agents\n", "opencode.json={\n  \"description\": \"docs/missing.md\",\n  \"instructions\": [\n    \"docs\\/missing.md\",\n    \"docs/\\u006Eone.md\"\n  ]\n}\n"],
            ["SYD0007 opencode.json:4: instructions entry 'docs/missing.md' matches no tracked file", "SYD0007 opencode.json:5: instructions entry 'docs/none.md' matches no tracked file"]
        },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task EveryInstructionsEntryMustMatchATrackedFileAsync(IEnumerable<string> files, IEnumerable<string> findings)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(files);

        outcome.AssertMessages(findings);
    }

    // The config of an entry on line 4 of a clean repository: the entry is the last item of the instructions array.
    private static string[] EntryOnLineFour(string entry)
        => ["AGENTS.md=# Agents\n", "opencode.json={\n  \"instructions\": [\n    \"AGENTS.md\",\n    " + JsonSerializer.Serialize(entry) + "\n  ]\n}\n"];

    // Entries that name a file outside the repository are no finding: they are advisory signals (#745, R-051). A '..' right after a
    // '**' keeps both segments and may name the parent of the root when the '**' stands for no segment, even when the file the other
    // reading would name is tracked, and an entry one of whose brace alternatives is outside is outside as a whole (#861).
    [Theory]
    [InlineData("/etc/x.md")]
    [InlineData("~/notes.md")]
    [InlineData("C:/x.md")]
    [InlineData("c:\\x.md")]
    [InlineData("\\x.md")]
    [InlineData("\\\\server\\share\\x.md")]
    [InlineData("../x.md")]
    [InlineData("docs/../../x.md")]
    [InlineData("docs/*/../../../x.md")]
    [InlineData("../**/*.md")]
    [InlineData("a\\..\\..\\x.md")]
    [InlineData("/etc/*.md")]
    [InlineData("**/../x.md")]
    [InlineData("**/../AGENTS.md")]
    [InlineData("{../x,y}.md")]
    public async Task AnEntryOutsideTheRepositoryIsAnAdvisorySignalNotAFindingAsync(string entry)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(EntryOnLineFour(entry));

        outcome.AssertMessages([]);
        AssertOutsideSignals(outcome, (entry, 4));
    }

    // Entries that look close to an outside path but are inside are patterns of the repository: they match nothing here.
    [Theory]
    [InlineData("~")]
    [InlineData("~x.md")]
    [InlineData("a/~/b.md")]
    [InlineData("C:x.md")]
    [InlineData("1:/x")]
    public async Task AnEntryThatOnlyLooksOutsideTheRepositoryIsCheckedAsAPatternAsync(string entry)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(EntryOnLineFour(entry));

        outcome.AssertMessages(["SYD0007 opencode.json:4: instructions entry '" + entry + "' matches no tracked file"]);
        AssertOutsideSignals(outcome);
    }

    // An outside entry and an inside missing entry in one config: one signal and one finding, each at its own line; a URL is neither (it is no signal either).
    [Fact]
    public async Task AnOutsideEntryAndAMissingEntryAreOneSignalAndOneFindingAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n", "opencode.json={\n  \"instructions\": [\n    \"/etc/x.md\",\n    \"https://example.com/x.md\",\n    \"docs/none.md\"\n  ]\n}\n"]);

        outcome.AssertMessages(["SYD0007 opencode.json:5: instructions entry 'docs/none.md' matches no tracked file"]);
        AssertOutsideSignals(outcome, ("/etc/x.md", 3));
    }

    // An entry is normalised first ('.' and empty segments dropped, a '..' removes the real name before it, '/' and '\\' both
    // separate): the normalised pattern is what is matched, so these entries name AGENTS.md or the root .md files, and are neither a finding nor a signal.
    [Theory]
    [InlineData("docs/../AGENTS.md")]
    [InlineData("./AGENTS.md")]
    [InlineData(".//./AGENTS.md")]
    [InlineData("./a/../AGENTS.md")]
    [InlineData("docs/../*.md")]
    [InlineData("docs\\..\\AGENTS.md")]
    public async Task AnInsideEntryThatNormalisesToATrackedFileIsNeitherAFindingNorASignalAsync(string entry)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(EntryOnLineFour(entry));

        outcome.AssertMessages([]);
        AssertOutsideSignals(outcome);
    }

    // An entry whose '..' segments stay inside the repository but whose normalised pattern names no tracked file (for 'a/..' the empty
    // pattern) is a SYD0007 finding that names the entry as written in the config; it is no signal and no SY-PATTERN. A '..' kept after
    // a '**' names no tracked file either, for no child of the index is named '..' (#861).
    [Theory]
    [InlineData("docs/../missing.md")]
    [InlineData("./a/../b.md")]
    [InlineData("a/..")]
    [InlineData("a/../")]
    [InlineData("AGENTS.md/")]
    [InlineData("AGENTS.md/.")]
    [InlineData("AGENTS.md\\")]
    [InlineData("docs\\..\\missing.md")]
    [InlineData("a/**/../x.md")]
    public async Task AnInsideEntryThatNormalisesToNoTrackedFileIsAFindingNamingTheEntryAsWrittenAsync(string entry)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(EntryOnLineFour(entry));

        outcome.AssertMessages(["SYD0007 opencode.json:4: instructions entry '" + entry + "' matches no tracked file"]);
        AssertOutsideSignals(outcome);
    }

    // A '..' right after a '**' keeps both segments: the '..' may stand at the root when the '**' stands for no segment, and it then names
    // the parent of the root — the entry is an advisory signal and no finding even when the repository tracks the file the collapsed
    // reading would name (#861).
    [Fact]
    public async Task ADoublestarFollowedByADotdotIsOutsideEvenWhenTheFileIsTrackedAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n", "docs/x.md=# X\n", "opencode.json={\"instructions\": [\"**/../docs/x.md\"]}"]);

        outcome.AssertMessages([]);
        AssertOutsideSignals(outcome, ("**/../docs/x.md", 1));
    }

    // The braces of an entry expand before the normalisation, and every alternative is normalised on its own: '{a/b,c}/../x.md' is
    // 'a/b/../x.md' and 'c/../x.md', which normalise to 'a/x.md' and 'x.md', and the entry names a tracked file through each of its
    // alternatives alone (#861).
    [Theory]
    [InlineData("a/x.md")]
    [InlineData("x.md")]
    public async Task TheAlternativesOfABraceGroupAreNormalisedOneByOneAsync(string tracked)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n", tracked + "=# X\n", "opencode.json={\"instructions\": [\"{a/b,c}/../x.md\"]}"]);

        outcome.AssertMessages([]);
        AssertOutsideSignals(outcome);
    }

    // Under a duplicate instructions key the last one counts: an outside entry of an earlier key is no signal, one of the last key is.
    [Theory]
    [InlineData("{\n  \"instructions\": [\"/etc/x.md\"],\n  \"instructions\": [\n    \"AGENTS.md\"\n  ]\n}\n", 0)]
    [InlineData("{\n  \"instructions\": [\"AGENTS.md\"],\n  \"instructions\": [\n    \"AGENTS.md\",\n    \"/etc/x.md\"\n  ]\n}\n", 5)]
    public async Task AnOutsideEntryUnderADuplicateInstructionsKeyIsASignalOnlyUnderTheLastKeyAsync(string config, int line)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(["AGENTS.md=# Agents\n", "opencode.json=" + config]);

        outcome.AssertMessages([]);
        if (line is 0)
        {
            AssertOutsideSignals(outcome);
        }
        else
        {
            AssertOutsideSignals(outcome, ("/etc/x.md", line));
        }
    }

    // The signals of the run that are about instructions entries: exactly the given entries at their lines, kind and path fixed.
    private static void AssertOutsideSignals(CheckedRepository outcome, params (string Entry, int Line)[] expected)
    {
        JsonElement[] signals = [.. outcome.Advisory().EnumerateArray().Where(signal => signal.GetProperty("kind").GetString() is "instructions-outside")];
        Assert.Equal(
            expected.Select(e => string.Create(CultureInfo.InvariantCulture, $"instructions-outside opencode.json:{e.Line}: instructions entry '{e.Entry}' is outside the repository, not measured")),
            signals.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.GetProperty("kind").GetString()} {s.GetProperty("path").GetString()}:{s.GetProperty("line").GetInt32()}: {s.GetProperty("message").GetString()}")),
            StringComparer.Ordinal);
    }

    // The signal is listed in the advisory section of the report, and it leaves the exit code at zero.
    [Fact]
    public async Task AnOutsideEntryIsListedInTheAdvisorySectionAndLeavesTheExitCodeAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(EntryOnLineFour("/etc/x.md"));

        outcome.Run.AssertExit(0);
        Assert.Contains("## Advisory (not gated)", outcome.Run.Output, StringComparison.Ordinal);
        Assert.Contains("- instructions-outside `opencode.json`:4: ", outcome.Run.Output, StringComparison.Ordinal);
        Assert.Contains("instructions entry '/etc/x.md' is outside the repository, not measured", outcome.Run.Output, StringComparison.Ordinal);
    }

    // A config that starts with a UTF-8 byte order mark (EF BB BF) is read as it is without a crash, and the line of an entry stays right.
    [Fact]
    public async Task AConfigWithAByteOrderMarkKeepsTheLineOfAnEntryAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("AGENTS.md=# Agents\n");
        string path = System.IO.Path.Combine(fixture.Root, "opencode.json");
        byte[] json = [.. new byte[] { 0xEF, 0xBB, 0xBF }, .. Encoding.UTF8.GetBytes("{\n  \"instructions\": [\n    \"docs/none.md\"\n  ]\n}\n")];
        await File.WriteAllBytesAsync(path, json, TestContext.Current.CancellationToken);
        _ = await fixture.GitAsync("add", "opencode.json");

        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(fixture);

        outcome.AssertMessages(["SYD0007 opencode.json:3: instructions entry 'docs/none.md' matches no tracked file"]);
    }

    [Fact]
    public async Task AnEntryThatMatchesOnlyAnUntrackedFileIsAFindingAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("AGENTS.md=# Agents\n", "opencode.json={\"instructions\": [\"notes/*.md\"]}");
        fixture.WriteAll("notes/local.md=# on the disk only\n");

        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(fixture);

        outcome.AssertMessages(["SYD0007 opencode.json:1: instructions entry 'notes/*.md' matches no tracked file"]);
    }

    // A long entry that the matcher can still be built from and that matches nothing is a SYD0007 finding, not a tool problem; the entry
    // is shown cut to 200 characters.
    [Fact]
    public async Task ALongEntryThatMatchesNothingIsAFindingAsync()
    {
        string pattern = new('x', 1000);

        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(["AGENTS.md=# Agents\n", "opencode.json={\"instructions\": [\"" + pattern + "\"]}"]);

        outcome.AssertMessages(["SYD0007 opencode.json:1: instructions entry '" + pattern[..200] + "' matches no tracked file"]);
    }

    // An entry too large for the matcher (the non-backtracking engine refuses an automaton past its node limit) stops the run: the
    // problem is SY-PATTERN, the exit code is 2, and the report is the report of a refusal.
    [Fact]
    public async Task AnEntryTheMatcherCannotBeBuiltFromExitsTwoWithSyPatternAsync()
    {
        string pattern = new('x', 5000);
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("AGENTS.md=# Agents\n", "opencode.json={\"instructions\": [\"" + pattern + "\"]}");

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertFailed("sy11a-docs: SY-PATTERN: instructions entry '" + pattern[..200] + "' could not be matched: ");
        run.AssertErrorSarif("SY-PATTERN");
        Assert.Contains("SY-PATTERN", run.Output, StringComparison.Ordinal);
    }

    // An entry whose only match is a link that names no file is a finding: the link to a directory and the dangling link match as
    // names, and a name that names no file is no match of the entry. A match through the link to the directory names the real file,
    // and it is no finding.
    [Fact]
    public async Task AnEntryThatMatchesOnlyALinkThatNamesNoFileIsAFindingAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        await fixture.TrackAsync("AGENTS.md", "# Agents\n");
        await fixture.TrackAsync("opencode.json", "{\"instructions\": [\"docs\", \"gone\", \"docs/x.md\"]}");
        string file = await fixture.WriteBlobAsync("# X\n");
        string docs = await fixture.WriteBlobAsync("real");
        string gone = await fixture.WriteBlobAsync("nowhere");
        await fixture.TrackIndexEntriesAsync([(Regular, file, "real/x.md"), (Symlink, docs, "docs"), (Symlink, gone, "gone")]);

        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(fixture);

        outcome.AssertMessages(
        [
            "SYD0007 opencode.json:1: instructions entry 'docs' matches no tracked file",
            "SYD0007 opencode.json:1: instructions entry 'gone' matches no tracked file",
        ]);
    }

    // The number of the links of the chain of the entry below: the cap of the links of a name is the chain bound of the resolver (8).
    private const int ChainLinks = 9;

    // The entry that spells the nine links of the chain: the first link at the root, the others below the directory the link before
    // it points at, and the file behind the last one.
    private static string ChainEntry()
        => string.Join('/', Enumerable.Range(1, ChainLinks).Select(level => "l" + Number(level))) + "/x.md";

    // The nine links of the chain of the entry, with the file behind them: the walk enters the ninth link of the name and the cap of
    // the resolver stops it.
    private static async Task TrackChainAsync(GitFixture fixture)
    {
        string file = await fixture.WriteBlobAsync("# X\n");
        List<(string Mode, string ObjectId, string Path)> entries = [];
        for (int level = 1; level <= ChainLinks; level++)
        {
            string target = level is 1 ? "d1" : "../d" + Number(level);
            string path = level is 1 ? "l1" : "d" + Number(level - 1) + "/l" + Number(level);
            entries.Add((Symlink, await fixture.WriteBlobAsync(target), path));
        }

        entries.Add((Regular, file, "d" + Number(ChainLinks) + "/x.md"));
        await fixture.TrackIndexEntriesAsync(entries);
    }

    // A name of more links than the cap of the resolver (8) stops the run: the walk enters the ninth link of the name, and the
    // problem is the SY-LINKS tool problem with exit 2.
    [Fact]
    public async Task AnEntryThatSpellsMoreLinksThanTheCapStopsTheRunAsSyLinksAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        await fixture.TrackAsync("opencode.json", "{\"instructions\": [\"" + ChainEntry() + "\"]}");
        await TrackChainAsync(fixture);

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertFailed("SY-LINKS", "the instructions entry of the repository names a path of more than 8 links");
        run.AssertErrorSarif("SY-LINKS");
    }

    // The number of the groups of the entry of many alternatives: fifteen groups of '{a,b}' are 32,768 alternatives, and the
    // expansion of the entry is under the bound of the expansion (100,000 patterns).
    private const int BraceGroups = 15;

    // The number of the directories of the wide tree: the root of the tree holds them and the config, and every alternative of
    // the entry spells them all.
    private const int WideTree = 10;

    // The entry of the many alternatives: the groups of '{a,b}' are the alternatives of the entry, and every one of them is a name
    // of the root of the wide tree.
    private static string ManyAlternativesEntry() => string.Concat(Enumerable.Repeat("{a,b}", BraceGroups));

    // The wide tree of the entry of many alternatives: the directories of the root, each with a file below it.
    private static async Task TrackWideTreeAsync(GitFixture fixture)
    {
        string file = await fixture.WriteBlobAsync("# X\n");
        await fixture.TrackIndexEntriesAsync(
            Enumerable.Range(0, WideTree).Select(slot => (Regular, file, "d" + Number(slot) + "/f.md")));
    }

    // An entry of many alternatives keeps one budget for the whole entry: every alternative of the entry spells the eleven children
    // of the root of the wide tree, and each of them alone stays under the bound of the walk (100,000 paths), while the 32,768
    // alternatives of the entry spell them 360,448 times together and pass it. The run stops as the SY-LINKS tool problem, and the
    // message is the one of the walk and not the one of the expansion (#861).
    [Fact]
    public async Task AnEntryOfManyAlternativesKeepsOneBudgetForTheWholeEntryAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        await fixture.TrackAsync("opencode.json", "{\"instructions\": [\"" + ManyAlternativesEntry() + "\"]}");
        await TrackWideTreeAsync(fixture);

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertFailed("SY-LINKS", "the walk of the instructions of the repository spells more than 100,000 paths");
        run.AssertErrorSarif("SY-LINKS");
    }
}
