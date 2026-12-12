using System.Text.Json;
using Sy11a.Docs.Repository;
using Sy11a.Docs.Rules;
using static Sy11a.Docs.Tests.LinkTestSupport;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The instructions walk (#901) against npm glob 13.0.5 with <c>{dot: true, follow: false, nodir: true}</c>: the match lists in
/// <c>Fixtures/glob13-links.json</c> are what real glob returned on the layout in the same file, tracked here as index entries.
/// </summary>
public sealed class InstructionWalkTests(InstructionWalkTests.TreeFixture tree, InstructionWalkTests.NamesFixture odd)
    : IClassFixture<InstructionWalkTests.TreeFixture>, IClassFixture<InstructionWalkTests.NamesFixture>
{
    // The odd names of a segment: the characters of a regular expression, the braces of a name, the case of a letter, the members of a
    // class of characters and the empty name.
    private static readonly string[] _oddNames =
    [
        "-.md",
        ".md",
        "A.md",
        "].md",
        "^.md",
        "a.md",
        "a+b.md",
        "a\\d.md",
        "b.md",
        "c.md",
        "x.md",
        "(x)|y.md",
        "$a^.md",
        "[a-Z].md",
        "[ab].md",
        "{{a}.md",
        "{a.md",
    ];

    private static JsonDocument Load()
        => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "glob13-links.json")));

    // The walk of the pattern, bounded by a count of steps and not by the clock (#1024): a correct
    // walk of the row's fixture stays under the step limit of the row, and a walk that never ends
    // fails the row on the count. The wall net around the helper is a hang guard alone — it is not
    // the bound of any row (#1024).
    private static async Task<IReadOnlyList<(string Name, string? File)>> MatchWithinBoundAsync(RepositorySnapshot snapshot, string pattern, int stepLimit)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Task<IReadOnlyList<(string Name, string? File)>> walk = Task.Run(async () => await InstructionWalk.MatchAsync(snapshot, [pattern], ct, stepLimit), ct);
        Task finished = await Task.WhenAny(walk, Task.Delay(TimeSpan.FromSeconds(60), TimeProvider.System, ct));
        Assert.True(ReferenceEquals(finished, walk), "the walk of '" + pattern + "' did not end within 60 seconds: the hang guard of the helper, not the bound of the row (#1024)");
        return await walk;
    }

    // The step limit of the rows on the tree of the fixture: ten steps per one of the 28 paths of
    // the fixture — 280 — is a count a correct walk of any pattern of the fixture stays well under.
    private const int TreeStepLimit = 280;

    public static TheoryData<string, string[]> Cases()
    {
        using JsonDocument document = Load();
        TheoryData<string, string[]> data = [];
        foreach (JsonElement testCase in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            data.Add(
                testCase.GetProperty("pattern").GetString()!,
                [.. testCase.GetProperty("matches").EnumerateArray().Select(match => match.GetString()!)]);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ThePatternMatchesWhatGlobMatchesAsync(string pattern, IReadOnlyList<string> matches)
    {
        IReadOnlyList<(string Name, string? File)> found = await MatchWithinBoundAsync(tree.Snapshot, pattern, TreeStepLimit);

        string[] names = [.. found.Select(match => match.Name)];
        Assert.Equal(matches, names, StringComparer.Ordinal);
        Assert.Equal(names.Order(StringComparer.Ordinal), names, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("loop/**/*.md", "loop/loop/top.md", "top.md")]
    [InlineData("shared/**/*.md", "shared/a.md", "common/dir/a.md")]
    [InlineData("file.md", "file.md", "real.md")]
    [InlineData("gone", "gone", null)]
    [InlineData("shared", "shared", null)]
    public async Task TheFileOfANameIsTheRegularFileItResolvesToAsync(string pattern, string name, string? file)
    {
        IReadOnlyList<(string Name, string? File)> found = await MatchWithinBoundAsync(tree.Snapshot, pattern, TreeStepLimit);

        Assert.Equal(file, Assert.Single(found, match => match.Name == name).File);
    }

    // The fan of d0..d7 (each directory five links to the next) makes a name through the fan hold exactly 8 links — at the cap, not past it —
    // and the eight `*` segments spell 5^8 visited paths, past the path bound of the walk: the count stops the walk, not the link cap (#901).
    // The step limit of the row sits above the walk's own bound of 100,000 paths, so the SY-LINKS stop comes first; a walk that never ends
    // fails the row at 200,001 steps, on the count (#1024).
    [Fact]
    public async Task AFanOfLinksPastTheBoundStopsTheWalkAsync()
    {
        const int depth = 8;
        using GitFixture fixture = await GitFixture.CreateAsync();
        string file = await fixture.WriteBlobAsync("x\n");
        List<string> links = [];
        for (int level = 1; level <= depth; level++)
        {
            links.Add(await fixture.WriteBlobAsync("../d" + Number(level)));
        }

        await fixture.TrackIndexEntriesAsync(
            Enumerable.Range(0, depth).SelectMany(level => Enumerable.Range(0, 5).Select(slot => (Symlink, links[level], "d" + Number(level) + "/l" + Number(slot))))
                .Append((Regular, file, "d" + Number(depth) + "/f.dat")));
        RepositorySnapshot snapshot = await RepositorySnapshot.LoadAsync(fixture.Root, TestContext.Current.CancellationToken);

        _ = await Assert.ThrowsAsync<LinkedPathsLimitException>(
            async () => await MatchWithinBoundAsync(snapshot, "d0/" + string.Join('/', Enumerable.Repeat("*", depth)), 200_000));
    }

    // A segment of many '*' against a name of 20,000 characters that almost
    // matches: the matchers of the walk do not backtrack, so the answer
    // comes without the timeout of the match (a backtracking matcher would
    // throw RegexMatchTimeoutException, which is SY-PATTERN, here). The
    // step limit of the row is ten steps of a fixture of one path (#1024).
    [Fact]
    public async Task ASegmentOfManyStarsAnswersWithoutBacktrackingAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        string blob = await fixture.WriteBlobAsync("x\n");
        string name = new string('a', 20_000) + "c";
        await fixture.TrackIndexEntriesAsync([(Regular, blob, name)]);
        RepositorySnapshot snapshot = await RepositorySnapshot.LoadAsync(fixture.Root, TestContext.Current.CancellationToken);

        IReadOnlyList<(string Name, string? File)> found = await MatchWithinBoundAsync(snapshot, "*a*a*a*a*a*a*b", 10);

        Assert.Empty(found);
    }

    // The repository of one file, for the walks that need no layout of their own.
    private static async Task<RepositorySnapshot> OneFileAsync(GitFixture fixture)
    {
        string blob = await fixture.WriteBlobAsync("x\n");
        await fixture.TrackIndexEntriesAsync([(Regular, blob, "a.md")]);
        return await RepositorySnapshot.LoadAsync(fixture.Root, TestContext.Current.CancellationToken);
    }

    // A pattern of nested groups that spells more patterns than the bound of the listing (100,000): seventeen groups of '{a,b}'
    // are 131,072 patterns, and the expansion of the entry stops as the SY-LINKS tool problem. The stop is in the expansion,
    // before the walk takes a step, so the step limit of the row is a small count the walk never reaches (#1024).
    [Fact]
    public async Task ABraceBombPastTheBoundStopsTheWalkAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        RepositorySnapshot snapshot = await OneFileAsync(fixture);

        string pattern = string.Concat(Enumerable.Repeat("{a,b}", 17)) + ".md";

        _ = await Assert.ThrowsAsync<LinkedPathsLimitException>(
            async () => await MatchWithinBoundAsync(snapshot, pattern, 1_000));
    }

    // The same pattern under the bound: thirteen groups are 8,192 patterns, the walk answers, and it matches no file. Every
    // pattern walks the one child of the root, so the honest walk is 8,192 steps and the step limit of the row is ten times
    // that, still under the walk's own bound of 100,000 paths (#1024).
    [Fact]
    public async Task ABraceGroupUnderTheBoundMatchesNothingAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        RepositorySnapshot snapshot = await OneFileAsync(fixture);

        string pattern = string.Concat(Enumerable.Repeat("{a,b}", 13)) + ".md";

        IReadOnlyList<(string Name, string? File)> found = await MatchWithinBoundAsync(snapshot, pattern, 81_920);

        Assert.Empty(found);
    }

    // A real index of 2,500 directories deep: the walk keeps a work list and not the call stack, so it answers and names the file.
    // The honest walk is 2,502 steps — one child per directory, the file and its emit — and the step limit of the row is ten
    // times that (#1024).
    [Fact]
    public async Task ADeepRealIndexDoesNotReachForTheCallStackAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        string blob = await fixture.WriteBlobAsync("x\n");
        string path = string.Join('/', Enumerable.Repeat("a", 2500)) + "/a.md";
        await fixture.TrackIndexEntriesAsync([(Regular, blob, path)]);
        RepositorySnapshot snapshot = await RepositorySnapshot.LoadAsync(fixture.Root, TestContext.Current.CancellationToken);

        IReadOnlyList<(string Name, string? File)> found = await MatchWithinBoundAsync(snapshot, "**", 25_000);

        (string name, string? file) = Assert.Single(found);
        Assert.Equal(path, name);
        Assert.Equal(path, file);
    }

    // The edges of a segment that the matcher of the whole path pinned (the matcher is gone, the walk reads the segment): the
    // characters of a regular expression are themselves, a brace of a name is a character, the case of a letter counts, an
    // empty alternative of a group is a name, and a class of characters is glob 13's (npm minimatch): one of the members it
    // lists, any character but them behind a '!' or a '^' (a '^' is a negation there, as a '!'), the range of a dash between
    // two members — a range that runs backwards is empty, and a class no member remains in matches nothing — and a ']' first
    // in a class and a '-' at its start are the members themselves — the class never names the segment that spells it, not
    // even when nothing else answers to it. The step limit of the rows is ten steps per one of the 17 names of the fixture, a
    // count the three patterns of the widest group of the rows stay well under (#1024).
    public static TheoryData<string, string[]> SegmentEdges()
    {
        return new TheoryData<string, string[]>
        {
            { "a+b.md", ["a+b.md"] },
            { "(x)|y.md", ["(x)|y.md"] },
            { "$a^.md", ["$a^.md"] },
            { "[ab].md", ["a.md", "b.md"] },
            { "[!a].md", ["-.md", "A.md", "].md", "^.md", "b.md", "c.md", "x.md"] },
            { "[^a].md", ["-.md", "A.md", "].md", "^.md", "b.md", "c.md", "x.md"] },
            { "[a-c].md", ["a.md", "b.md", "c.md"] },
            { "[a-cx].md", ["a.md", "b.md", "c.md", "x.md"] },
            { "[a-Z].md", [] },
            { "[9-0].md", [] },
            { "[-a].md", ["-.md", "a.md"] },
            { "[]].md", ["].md"] },
            { "{{a}.md", ["{{a}.md"] },
            { "{a.md", ["{a.md"] },
            { "a\\d.md", ["a\\d.md"] },
            { "A.md", ["A.md"] },
            { "a.md", ["a.md"] },
            { "*.MD", [] },
            { "{a,}.md", [".md", "a.md"] },
            { "{a,{b,c}}.md", ["a.md", "b.md", "c.md"] },
        };
    }

    [Theory]
    [MemberData(nameof(SegmentEdges))]
    public async Task ASegmentMatchesTheNameItSpellsAsync(string pattern, IReadOnlyList<string> matches)
    {
        IReadOnlyList<(string Name, string? File)> found = await MatchWithinBoundAsync(odd.Snapshot, pattern, 170);

        string[] spelled = [.. found.Select(match => match.Name)];
        Assert.Equal(matches, spelled, StringComparer.Ordinal);
        Assert.Equal(spelled.Order(StringComparer.Ordinal), spelled, StringComparer.Ordinal);
    }

    /// <summary>
    /// The repository of the layout, built once for the class.
    /// </summary>
    public sealed class TreeFixture : IAsyncLifetime
    {
        private GitFixture? _repository;

        internal RepositorySnapshot Snapshot { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            _repository = await GitFixture.CreateAsync();
            using JsonDocument document = Load();
            foreach (JsonElement entry in document.RootElement.GetProperty("layout").EnumerateArray())
            {
                string path = entry.GetProperty("path").GetString()!;
                string? kind = entry.GetProperty("kind").GetString();
                if (kind is "file")
                {
                    await _repository.TrackAsync(path, "# " + path + "\n");
                }
                else if (kind is "link")
                {
                    _ = await _repository.TrackAsAsync(Symlink, path, entry.GetProperty("target").GetString()!);
                }
            }

            Snapshot = await _repository.SnapshotAsync();
        }

        public ValueTask DisposeAsync()
        {
            _repository?.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// The repository of the odd names, built once for the class.
    /// </summary>
    public sealed class NamesFixture : IAsyncLifetime
    {
        private GitFixture? _repository;

        internal RepositorySnapshot Snapshot { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            _repository = await GitFixture.CreateAsync();
            string blob = await _repository.WriteBlobAsync("x\n");
            await _repository.TrackIndexEntriesAsync([.. _oddNames.Select(name => (Regular, blob, name))]);
            Snapshot = await RepositorySnapshot.LoadAsync(_repository.Root, TestContext.Current.CancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            _repository?.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
